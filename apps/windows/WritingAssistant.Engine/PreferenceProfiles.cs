using System.Security.Cryptography;
using System.Text;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed class PreferenceProfiles
{
    private readonly string directory;
    private ProfileIndex index;
    private PreferenceState state;

    public PreferenceProfiles(string directory)
    {
        this.directory = Path.GetFullPath(directory);
        index = PreferenceFiles.Read<ProfileIndex>(IndexPath) ?? new(Guid.NewGuid().ToString("N"), null, []);
        state = Load(index.Active);
    }

    private string IndexPath => Path.Combine(directory, "profiles.json");
    public PreferenceAccount? Active => index.Active;
    public IReadOnlyList<PreferenceAccount> Accounts => index.Accounts;
    public PreferenceState State => state;

    public static string ProfileId(PreferenceAccount account) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(account.Endpoint + "\n" + account.Id)));

    private string StatePath(PreferenceAccount? account) =>
        Path.Combine(directory, (account is null ? "local" : ProfileId(account)) + ".json");

    public void Switch(PreferenceAccount? account)
    {
        if (account is not null)
            account = PreferenceAccount.Create(account.Endpoint, account.Id);
        var next = Load(account);
        var accounts = account is null ? index.Accounts : index.Accounts.Append(account).Distinct().ToArray();
        var updated = index with { Active = account, Accounts = accounts };
        PreferenceFiles.Save(IndexPath, updated);
        index = updated;
        state = next;
    }

    public void Set(string key, string? value) => Set([(key, value)]);

    public void Set(IEnumerable<(string Key, string? Value)> changes)
    {
        var next = state;
        foreach (var (key, value) in changes)
            next = next.Set(index.Device, key, value);
        if (ReferenceEquals(next, state))
            return;
        // Persist the replica identity before publishing its first change.
        PreferenceFiles.Save(IndexPath, index);
        Save(next);
    }

    public bool Merge(PreferenceAccount account, PreferenceState remote)
    {
        if (Active != account)
            return false;
        remote.Validate();
        Save(state.Merge(remote));
        return true;
    }

    private PreferenceState Load(PreferenceAccount? account)
    {
        var settings = PreferenceFiles.Read<PreferenceState>(StatePath(account)) ?? PreferenceState.Empty();
        settings.Validate();
        return settings;
    }

    private void Save(PreferenceState next)
    {
        if (ReferenceEquals(next, state))
            return;
        PreferenceFiles.Save(StatePath(Active), next);
        state = next;
    }

    private sealed record ProfileIndex(string Device, PreferenceAccount? Active, PreferenceAccount[] Accounts);
}
