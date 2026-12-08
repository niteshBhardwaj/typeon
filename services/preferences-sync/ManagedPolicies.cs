using TypeOn.Preferences;

internal sealed class ManagedPolicies
{
    private readonly Dictionary<string, ManagedPolicy> policies;

    public ManagedPolicies(IConfiguration configuration, IEnumerable<string> accounts)
    {
        var settings = configuration.GetSection("ManagedPolicy");
        var groups = settings.GetSection("Groups").GetChildren().ToDictionary(group => group.Key, ReadGroup, StringComparer.Ordinal);
        int lifetime = settings.GetValue("LifetimeSeconds", 300);
        var known = accounts.ToHashSet(StringComparer.Ordinal);
        policies = new(StringComparer.Ordinal);
        foreach (var assignment in settings.GetSection("Accounts").GetChildren())
        {
            string[] memberships = Split(assignment.Value);
            if (!known.Contains(assignment.Key) || memberships.Length == 0 || memberships.Any(group => !groups.ContainsKey(group)))
                throw new InvalidOperationException("A work policy account or group is unknown.");
            var rules = memberships.Select(group => groups[group]).ToArray();
            ManagedPolicy effective = new(assignment.Key, memberships, rules.Max(rule => rule.Deployment),
                rules.SelectMany(rule => rule.Excluded).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                rules.Aggregate(ManagedFeature.None, (mask, rule) => mask | rule.Disabled), lifetime,
                rules.SelectMany(rule => rule.Domains.Entries).Distinct(StringComparer.Ordinal).ToArray(),
                rules.Aggregate(SensitiveData.None, (mask, rule) => mask | rule.Redact));
            if (!effective.IsValid(assignment.Key))
                throw new InvalidOperationException("A work policy account has invalid settings.");
            policies.Add(assignment.Key, effective);
        }
    }

    public ManagedPolicy? Get(string account) => policies.GetValueOrDefault(account);

    public bool Allows(string account, ManagedFeature feature) => Get(account) is not { } policy ||
        policy.Deployment != ClientDeployment.Blocked && (policy.Disabled & feature) == 0;

    private static (ClientDeployment Deployment, string[] Excluded, ManagedFeature Disabled, DomainExclusions Domains,
        SensitiveData Redact) ReadGroup(IConfigurationSection group)
    {
        string[] excluded = Split(group["ExcludedApps"]);
        if (!PreferenceAccount.ValidId(group.Key) || !ManagedPolicy.ValidExecutables(excluded) ||
            !Enum.TryParse(group["Deployment"] ?? nameof(ClientDeployment.Available), ignoreCase: true, out ClientDeployment deployment) ||
            !Enum.IsDefined(deployment) ||
            !Enum.TryParse(group["Disabled"] ?? nameof(ManagedFeature.None), ignoreCase: true, out ManagedFeature disabled) ||
            (disabled & ~ManagedPolicy.AllFeatures) != 0 ||
            !Enum.TryParse(group["Redact"] ?? nameof(SensitiveData.None), ignoreCase: true, out SensitiveData redact) ||
            (redact & ~ContentRedaction.All) != 0)
            throw new InvalidOperationException("Invalid work group policy.");
        return (deployment, excluded, disabled, new(Split(group["ExcludedDomains"])), redact);
    }

    private static string[] Split(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.Ordinal).ToArray();
}
