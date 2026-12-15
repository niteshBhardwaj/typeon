using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;

namespace TypeOn.Preferences;

public enum ClientDeployment { Available, Managed, Blocked }

[Flags]
public enum ManagedFeature { None = 0, Ai = 1, Rewrite = 2, Authorship = 4, WorkspaceAgents = 8 }

public sealed record ManagedPolicy(string Account, string[] Groups, ClientDeployment Deployment,
    string[] ExcludedApps, ManagedFeature Disabled, int LifetimeSeconds, string[]? ExcludedDomains = null,
    SensitiveData Redact = SensitiveData.None)
{
    public const int MaximumLifetimeSeconds = 900;
    public const ManagedFeature AllFeatures = ManagedFeature.Ai | ManagedFeature.Rewrite |
        ManagedFeature.Authorship | ManagedFeature.WorkspaceAgents;

    public bool IsValid(string account) => Account == account && PreferenceAccount.ValidId(Account) &&
        Groups is { Length: >= 1 and <= 32 } && Groups.All(PreferenceAccount.ValidId) &&
        Enum.IsDefined(Deployment) && ValidExecutables(ExcludedApps) && (Disabled & ~AllFeatures) == 0 &&
        LifetimeSeconds is >= 30 and <= MaximumLifetimeSeconds && (Redact & ~ContentRedaction.All) == 0 &&
        ValidDomains(ExcludedDomains);

    private static bool ValidDomains(string[]? rules)
    {
        try { _ = new DomainExclusions(rules ?? []); return true; }
        catch (ArgumentException) { return false; }
    }

    public static bool ValidExecutables(string[]? names) => names is { Length: <= 512 } &&
        names.All(name => name is { Length: > 0 and <= 128 } &&
            Regex.IsMatch(name, @"\A[\p{L}\p{N}_ .()+-]+\.exe\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
}

public sealed record ManagedDevice(ClientDeployment Deployment, string? WorkOrigin, string[] ExcludedApps, bool CentralInstall,
    DomainExclusions? Domains = null, SensitiveData Redact = SensitiveData.None)
{
    public static ManagedDevice Available { get; } = new(ClientDeployment.Available, null, [], false);
    public static ManagedDevice Blocked { get; } = new(ClientDeployment.Blocked, null, [], false);
}

// A lease stays in memory. Restarting, switching accounts, and signing out require another authenticated lookup.
public sealed class ManagedAccess(ManagedDevice device, PreferenceAccount? account, TimeProvider clock,
    bool knownWork = false)
{
    private Lease? lease;
    private int waiting = account is null ? 0 : 1;
    private int workPolicySeen = knownWork ? 1 : 0;

    public bool CanCheck => CanCheckWith(Policy);

    public bool AllowsPersonalInference => device.WorkOrigin is null && device.Deployment == ClientDeployment.Available &&
        Volatile.Read(ref waiting) == 0 && Volatile.Read(ref workPolicySeen) == 0;

    public string[] ExcludedApps => [.. device.ExcludedApps, .. (Policy?.ExcludedApps ?? [])];

    public DomainExclusions Domains => CurrentLease?.Domains ?? device.Domains ?? DomainExclusions.Empty;

    public SensitiveData Redact => device.Redact | (Policy?.Redact ?? SensitiveData.None);

    public bool CanReadApp(string executable)
    {
        var policy = Policy;
        return CanCheckWith(policy) && !HasExcludedApp(device.ExcludedApps, executable) &&
            !HasExcludedApp(policy?.ExcludedApps, executable);
    }

    private static bool HasExcludedApp(string[]? names, string executable)
    {
        if (names is null) return false;
        foreach (string name in names)
            if (name.AsSpan(0, name.Length - 4).Equals(executable, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public bool Allows(ManagedFeature feature)
    {
        var policy = Policy;
        return CanCheckWith(policy) && ((policy?.Disabled ?? ManagedFeature.None) & feature) == 0;
    }

    public bool CanFetch => account is not null && device.Deployment != ClientDeployment.Blocked &&
        (device.Deployment != ClientDeployment.Managed || device.CentralInstall) &&
        (device.WorkOrigin is null || device.WorkOrigin == account.Endpoint);

    private bool CanCheckWith(ManagedPolicy? policy) =>
        device.Deployment != ClientDeployment.Blocked && (policy is not null ?
            policy.Deployment != ClientDeployment.Blocked && (policy.Deployment != ClientDeployment.Managed || device.CentralInstall) :
            device.WorkOrigin is null && device.Deployment == ClientDeployment.Available &&
            Volatile.Read(ref waiting) == 0 && Volatile.Read(ref workPolicySeen) == 0);

    private ManagedPolicy? Policy => CurrentLease?.Policy;

    private Lease? CurrentLease
    {
        get
        {
            var current = Volatile.Read(ref lease);
            return current is not null && clock.GetElapsedTime(current.Started) < TimeSpan.FromSeconds(current.Policy.LifetimeSeconds)
                ? current : null;
        }
    }

    public void SetPolicy(ManagedPolicy? policy, long started)
    {
        if (!CanFetch || policy is not null && !policy.IsValid(account!.Id))
            throw new InvalidDataException("The work policy does not match this session.");
        if (policy is not null)
            Volatile.Write(ref workPolicySeen, 1);
        Volatile.Write(ref lease, policy is null ? null : new(policy, started,
            new DomainExclusions((device.Domains ?? DomainExclusions.Empty).Entries.Concat(policy.ExcludedDomains ?? []))));
        CompleteLookup();
    }

    public void CompleteLookup() => Volatile.Write(ref waiting, 0);

    private sealed record Lease(ManagedPolicy Policy, long Started, DomainExclusions Domains);
}

public sealed class ManagedPolicyClient
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(4),
        MaxResponseContentBufferSize = 262144
    };

    public async Task<ManagedPolicy?> Read(PreferenceAccount account, string key, CancellationToken token = default)
    {
        account = PreferenceAccount.Create(account.Endpoint, account.Id);
        if (!PreferenceAccount.ValidAccessKey(key))
            throw new ArgumentException("The access key has the wrong format.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(account.Endpoint), "v1/managed-policy/" + account.Id));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var response = await Http.SendAsync(request, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return null;
        response.EnsureSuccessStatusCode();
        var policy = await response.Content.ReadFromJsonAsync<ManagedPolicy>(PreferenceFiles.Json, token).ConfigureAwait(false);
        return policy?.IsValid(account.Id) == true ? policy : throw new InvalidDataException("Invalid work policy.");
    }
}
