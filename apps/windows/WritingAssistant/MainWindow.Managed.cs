using System.Security;
using Microsoft.UI.Dispatching;
using Microsoft.Win32;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly ManagedPolicyClient workPolicyClient = new();
    private readonly DomainExclusions sessionDomains;
    private readonly SensitiveData sessionRedaction;
    private ManagedDevice workDevice = ManagedDevice.Available;
    private ManagedAccess workAccess = new(ManagedDevice.Available, null, TimeProvider.System);
    private DispatcherQueueTimer? workPolicyTimer;
    private CancellationTokenSource? workRefresh;
    private long? lastWorkLookup;
    private readonly HashSet<PreferenceAccount> knownWork = [];
    private (bool CanCheck, ManagedFeature Disabled, string Apps, string Domains, SensitiveData Redact, bool PersonalInference)? appliedWorkPolicy;
    private CancellationTokenSource contentRevoked = new();

    private bool ManagedCheckingAllowed => !SessionSuspended && Volatile.Read(ref workAccess).CanCheck;
    // Timing runs must reject other foreground applications before the first field lookup.
    private bool SessionAllows(string executable) => !testEditorOnly ||
        executable.Equals("WritingAssistant.TestEditor", StringComparison.OrdinalIgnoreCase);
    private bool ManagedAppAllowed(string executable) =>
        !SessionSuspended && SessionAllows(executable) && Volatile.Read(ref workAccess).CanReadApp(executable);
    private bool AllowsFeature(ManagedFeature feature) => Volatile.Read(ref workAccess).Allows(feature);
    private bool ManagedTargetAllowed(FocusedTarget target)
    {
        var access = Volatile.Read(ref workAccess);
        return !SessionSuspended && SessionAllows(target.Executable) && access.CanReadApp(target.Executable) &&
            (!FocusMonitor.IsBrowser(target.Executable) || access.Domains.Allows(target.DocumentHosts));
    }

    private bool CanInspectTarget(FocusedTarget target) => CanInspectApps && ManagedTargetAllowed(target) &&
        !LocallyExcluded(target.Executable);

    // Worker threads must not query CheckingToggle or other WinUI controls.
    // Capture the current policy lifetime so a revoke followed by re-enable
    // cannot revive an in-flight edit from an earlier preview.
    private Func<bool> CaptureRewritePermission(FocusedTarget target)
    {
        var lifetime = contentRevoked.Token;
        int generation = accountGeneration;
        return () => !lifetime.IsCancellationRequested && generation == Volatile.Read(ref accountGeneration) &&
            ManagedTargetAllowed(target) && AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite);
    }

    // ManagedTargetAllowed already checks the live device and account policy.
    // The selection timer only needs the two local lists after that check.
    private bool LocallyExcluded(string executable) =>
        AppExclusions.ContainsExecutable(exclusions, executable) ||
        AppExclusions.ContainsExecutable(sessionExclusions, executable);

    private IEnumerable<string> AllowedExclusions() => exclusions.Concat(sessionExclusions)
        .Concat(Volatile.Read(ref workAccess).ExcludedApps);

    private void InitializeManagedPolicy()
    {
        workDevice = ReadEffectiveDevice();
        ResetManagedAccount();
        workPolicyTimer = DispatcherQueue.CreateTimer();
        workPolicyTimer.Interval = TimeSpan.FromSeconds(1);
        workPolicyTimer.Tick += (_, _) =>
        {
            var device = ReadEffectiveDevice();
            if (device.Deployment != workDevice.Deployment || device.WorkOrigin != workDevice.WorkOrigin ||
                device.CentralInstall != workDevice.CentralInstall || !device.ExcludedApps.SequenceEqual(workDevice.ExcludedApps) ||
                device.Redact != workDevice.Redact ||
                !(device.Domains ?? DomainExclusions.Empty).Entries.SequenceEqual((workDevice.Domains ?? DomainExclusions.Empty).Entries))
            {
                workDevice = device;
                ResetManagedAccount();
            }
            else
            {
                ApplyManagedPolicy();
                _ = RefreshManagedPolicy();
            }
        };
        workPolicyTimer.Start();
    }

    private void ResetManagedAccount()
    {
        workRefresh?.Cancel();
        workRefresh = null;
        lastWorkLookup = null;
        var account = profiles?.Active;
        Volatile.Write(ref workAccess, new(workDevice, account, TimeProvider.System,
            account is not null && knownWork.Contains(account)));
        ApplyManagedPolicy();
        _ = RefreshManagedPolicy();
    }

    private async Task RefreshManagedPolicy()
    {
        var access = workAccess;
        var clock = TimeProvider.System;
        if (workRefresh is not null || !access.CanFetch || profiles?.Active is not { } account ||
            preferenceLifetime.IsCancellationRequested ||
            lastWorkLookup is { } last && clock.GetElapsedTime(last) < TimeSpan.FromSeconds(15))
            return;

        long started = clock.GetTimestamp();
        lastWorkLookup = started;
        using var refresh = new CancellationTokenSource();
        workRefresh = refresh;
        try
        {
            var policy = await workPolicyClient.Read(account, ReadKey(account), refresh.Token);
            if (ReferenceEquals(workAccess, access) && !refresh.IsCancellationRequested)
            {
                if (policy is not null)
                    knownWork.Add(account);
                access.SetPolicy(policy, started);
            }
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            // The previous lease, if any, keeps its original deadline.
        }
        finally
        {
            if (ReferenceEquals(workRefresh, refresh))
            {
                workRefresh = null;
                access.CompleteLookup();
                ApplyManagedPolicy();
            }
        }
    }

    private void ApplyManagedPolicy()
    {
        var access = workAccess;
        if (!SharedDraftsAllowed)
            DropSharedDraft("Shared drafts are unavailable under the current policy.");
        RefreshSharingControls();
        ManagedFeature disabled = ManagedFeature.None;
        foreach (var feature in Enum.GetValues<ManagedFeature>())
            if (!access.Allows(feature))
                disabled |= feature;
        var next = (access.CanCheck, Disabled: disabled, Apps: string.Join(",", access.ExcludedApps),
            Domains: string.Join(",", access.Domains.Entries), Redact: access.Redact, PersonalInference: access.AllowsPersonalInference);
        if (appliedWorkPolicy == next)
            return;
        bool contentChanged = appliedWorkPolicy is { } previous && (previous.Domains != next.Domains || previous.Redact != next.Redact);
        appliedWorkPolicy = next;
        var prior = contentRevoked;
        contentRevoked = new();
        prior.Cancel();
        prior.Dispose();
        guidedWriting?.Close();
        ManagedStatus.Text = next.CanCheck ? "" : "Checking is off. A current work policy and an approved installation are required.";
        if (contentChanged || !next.CanCheck || !AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite))
            ClearPausedWriter();
        if (contentChanged || !AllowsFeature(ManagedFeature.Ai))
            CloseChat();
        if (contentChanged)
        {
            rewriteWindow?.Close();
            draftWindow?.Close();
            workspaceWindow?.CloseConnectedTools();
        }
        if (!AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite))
            voiceWindow?.Close();
        if (!AllowsFeature(ManagedFeature.WorkspaceAgents))
            StopWorkspace();
        CloseReviewForPreferences();
        snippetWindow?.Close();
        candidate = null;
        currentParagraph = null;
        previousSnippetParagraph = null;
        UpdateCheckingState();
        focusMonitor.Invalidate();
        trace?.Policy(next.CanCheck ? "WorkPolicyAllowsChecking" : "WorkPolicyBlocksChecking");
    }

    private InferenceContentPolicy GetInferencePolicy()
    {
        var access = Volatile.Read(ref workAccess);
        var redact = access.Redact;
        var session = activeSession;
        return new(redact, contentRevoked.Token, () => session is not null && ReferenceEquals(activeSession, session) &&
            ReferenceEquals(Volatile.Read(ref workAccess), access) &&
            access.Allows(ManagedFeature.Ai) && access.Redact == redact);
    }

    private ManagedDevice ReadEffectiveDevice()
    {
        var device = ReadDevicePolicy();
        try
        {
            return device with
            {
                Domains = new((device.Domains ?? DomainExclusions.Empty).Entries.Concat(sessionDomains.Entries)),
                Redact = device.Redact | sessionRedaction,
            };
        }
        catch (ArgumentException) { return ManagedDevice.Blocked; }
    }

    private static ManagedDevice ReadDevicePolicy()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var policy = machine.OpenSubKey(@"Software\Policies\TypeOn");
            if (policy is null)
                return ManagedDevice.Available;
            string? origin = policy.GetValue("WorkOrigin") as string;
            if (!Enum.TryParse(policy.GetValue("Deployment") as string ?? nameof(ClientDeployment.Available),
                    ignoreCase: true, out ClientDeployment deployment) || !Enum.IsDefined(deployment))
                return ManagedDevice.Blocked;
            if (origin is not null)
            {
                origin = PreferenceAccount.Create(origin, "device").Endpoint;
                if (new Uri(origin).Scheme != Uri.UriSchemeHttps)
                    return ManagedDevice.Blocked;
            }
            if (deployment == ClientDeployment.Managed && origin is null)
                return ManagedDevice.Blocked;
            string[] denied = (policy.GetValue("ExcludedApps") as string ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (!ManagedPolicy.ValidExecutables(denied))
                return ManagedDevice.Blocked;
            string installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TypeOn", "WritingAssistant.exe");
            bool central = string.Equals(installed, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase);
            var domains = new DomainExclusions((ReadString("ExcludedDomains") ?? "")
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
            if (!Enum.TryParse(ReadString("Redact") ?? nameof(SensitiveData.None), true, out SensitiveData redact) ||
                (redact & ~ContentRedaction.All) != 0)
                return ManagedDevice.Blocked;
            return new(deployment, origin, denied, central, domains, redact);

            string? ReadString(string name) => policy.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
            {
                null => null,
                string value => value,
                _ => throw new ArgumentException("Invalid content policy value."),
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return ManagedDevice.Blocked;
        }
    }
}
