using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace TypeOn.Inference;

public sealed record InferenceGrant(Guid ContextId, ulong Revision, string Channel, DateTimeOffset ExpiresAt);

public sealed record InferenceRequest(int SchemaVersion, Guid ContextId, Guid RequestId, ulong Revision, string Operation,
    string Locale, string Passage, string Instruction,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] VoiceSelection? Voice = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TargetLocale = null)
{
    public const int Version = 1;
    public const int MaxInstructionLength = 1024;
    [JsonIgnore]
    public string? Channel => Operation switch { "correct" or "draft" or "rewrite" or "translate" => "generation", "chat" => "chat", _ => null };

    public bool IsValid() => SchemaVersion == Version && ContextId != Guid.Empty && RequestId != Guid.Empty && Channel is not null &&
        Locale is { Length: > 0 and <= 35 } && Regex.IsMatch(Locale, @"\A[a-zA-Z]{2,8}(?:-[a-zA-Z0-9]{1,8})*\z") &&
        ValidText(Passage, 4096) && ValidText(Instruction, MaxInstructionLength) &&
        (Voice is null || Operation == "rewrite" && Voice.Revision != Guid.Empty && Enum.IsDefined(Voice.Audience)) &&
        (Operation switch
        {
            "draft" => Passage.Length == 0,
            "chat" => true,
            _ => !string.IsNullOrWhiteSpace(Passage),
        }) &&
        (Operation == "translate" ? WritingLanguages.CanTranslate(Locale) &&
            WritingLanguages.CanTranslate(TargetLocale) && TargetLocale != Locale && Passage.Length <= 4000 :
            TargetLocale is null) &&
        (Operation is not ("draft" or "chat") || !string.IsNullOrWhiteSpace(Instruction));

    internal static bool ValidText(string? text, int limit) => text is not null && text.Length <= limit &&
        !text.Any(c => char.IsControl(c) && c is not ('\t' or '\r' or '\n'));
}

public sealed record InferencePreview(int SchemaVersion, Guid ContextId, Guid RequestId, ulong Revision, string[] Alternatives)
{
    public const int MaxResponseBytes = 96 * 1024;

    public bool Matches(InferenceRequest request) => SchemaVersion == request.SchemaVersion && ContextId == request.ContextId &&
        RequestId == request.RequestId && Revision == request.Revision && Alternatives is { Length: >= 1 and <= 3 } &&
        Alternatives.All(text => !string.IsNullOrWhiteSpace(text) && InferenceRequest.ValidText(text, 4096));
}

public sealed record InferenceError(string Code);

public sealed record InferenceCapabilities(string Account, bool Chat, bool ChatAttachments);
