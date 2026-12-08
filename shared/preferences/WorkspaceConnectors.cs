using System.Text.Json.Serialization;

namespace TypeOn.Preferences;

[Flags]
public enum ConnectorScope { None = 0, ReadEvidence = 1, CreateReviewItem = 2 }
public enum ClaimSupport { Insufficient, Supported, Conflicting }

public sealed record AgentDefinition(string Id, int Version, string Name, string Instructions,
    ConnectorScope Scopes, bool Revoked = false)
{
    public const string BuiltInId = "knowledge-checker";
    public const string QueueAgentId = "review-queue";
    public const ConnectorScope AllScopes = ConnectorScope.ReadEvidence | ConnectorScope.CreateReviewItem;
    public static bool ValidScopes(ConnectorScope scopes) => scopes != ConnectorScope.None && (scopes & ~AllScopes) == 0;
    public static bool ValidText(string? text, int limit) =>
        text is { Length: > 0 } && text.Length <= limit && !string.IsNullOrWhiteSpace(text) &&
        !text.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));
}

public sealed record AgentInstallation(string Id, int Version);
public sealed record ConnectorSource(string Id, string Title);
public sealed record ConnectorDocument(string Id, string Title, string Text);
public sealed record ConnectorCatalog(string Account, string Organization, string Group, ConnectorScope AllowedScopes,
    ConnectorScope ConnectedScopes, bool CanPublish, AgentDefinition[] Agents, AgentInstallation[] Installed,
    ConnectorSource[] Sources);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ConnectWorkspace(ConnectorScope Scopes);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AgentPublish(string Id, int ExpectedVersion, string Name, string Instructions, ConnectorScope Scopes);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AgentVersionInput(string Id, int Version);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClaimInput(string AgentId, int Version, string Claim);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QueuePreviewInput(string AgentId, int Version, string Title, string Body);

public sealed record ClaimCitation(string SourceId, string Title, string Passage, bool Conflicts);
public sealed record ClaimEvidence(ClaimSupport Support, ClaimCitation[] Citations);
public sealed record QueuePreview(Guid Id, string Destination, string Title, string Body, DateTimeOffset ExpiresAt)
{
    public const string LocalDestination = "Local review queue";
}
public sealed record QueueReceipt(Guid Id, long ItemNumber, string Destination, DateTimeOffset ApprovedAt);
