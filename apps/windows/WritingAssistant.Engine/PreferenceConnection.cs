using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public enum ConnectionField { Address, AccountId, AccessKey }

public sealed record ConnectionError(ConnectionField Field, string Message);

public static class PreferenceConnection
{
    // Input validation has no network or credential-store side effects.
    // Only the account descriptor can escape this method. Never return the key.
    public static ConnectionError? Validate(string address, string id, string key, out PreferenceAccount? account)
    {
        account = null;
        if (string.IsNullOrWhiteSpace(address))
            return new(ConnectionField.Address, "Enter the TypeOn service address.");

        id = id.Trim();
        if (!PreferenceAccount.ValidId(id))
            return new(ConnectionField.AccountId, "Use 1 to 64 lowercase letters, digits, hyphens or underscores for your account ID.");

        PreferenceAccount candidate;
        try
        {
            candidate = PreferenceAccount.Create(address, id);
        }
        catch (ArgumentException)
        {
            return new(ConnectionField.Address, "Enter an HTTPS service address without a path, such as https://sync.example.com.");
        }

        if (!PreferenceAccount.ValidAccessKey(key))
            return new(ConnectionField.AccessKey, "Enter the full TypeOn access key without spaces.");

        account = candidate;
        return null;
    }
}
