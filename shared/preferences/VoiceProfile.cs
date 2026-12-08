using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace TypeOn.Inference;

public enum VoiceAudience { Message, Document }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VoiceTraits(string Register, string SentenceLength, bool Contractions)
{
    public bool IsValid() => Register is "neutral" or "formal" or "conversational" &&
        SentenceLength is "short" or "balanced" or "varied";

    public string Instruction(VoiceAudience audience)
    {
        if (!IsValid() || !Enum.IsDefined(audience))
            throw new ArgumentException("Choose valid voice traits and an audience.");
        string medium = audience == VoiceAudience.Message ? "a message" : "a document";
        string length = SentenceLength switch
        {
            "short" => "Prefer short sentences.",
            "varied" => "Vary sentence length and use longer sentences where they help.",
            _ => "Use balanced sentence lengths.",
        };
        return $"Match the writer's {Register} voice for {medium}. {length} " +
            (Contractions ? "Use natural contractions where they fit." : "Avoid contractions.");
    }
}

public sealed record VoiceProfile(Guid Revision, VoiceTraits Message, VoiceTraits Document)
{
    public bool IsValid() => Revision != Guid.Empty && Message?.IsValid() == true && Document?.IsValid() == true;
    public VoiceTraits For(VoiceAudience audience) => audience switch
    {
        VoiceAudience.Message => Message,
        VoiceAudience.Document => Document,
        _ => throw new ArgumentOutOfRangeException(nameof(audience)),
    };
}

public sealed record VoiceAccess(string Account, VoiceProfile? Profile, bool Enabled = true);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VoiceUpdate(Guid? ExpectedRevision, VoiceTraits Message, VoiceTraits Document);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VoiceSelection(Guid Revision, VoiceAudience Audience);

public static partial class VoiceEnrollment
{
    public const int SampleLimit = 2400;

    public static VoiceTraits Analyze(string text, bool authorized)
    {
        if (!authorized)
            throw new ArgumentException("Confirm that you have permission to use both writing samples.");
        if (!InferenceRequest.ValidText(text, SampleLimit))
            throw new ArgumentException("Use a sample of up to 2,400 characters.");
        int[] lengths = Sentences().Split(text).Select(sentence => Words().Count(sentence)).Where(count => count != 0).ToArray();
        if (lengths.Length < 2 || lengths.Sum() < 20)
            throw new ArgumentException("Use at least 20 words and two sentences for each sample.");
        bool contractions = Contractions().IsMatch(text);
        return new(contractions || Conversational().IsMatch(text) ? "conversational" :
            Formal().IsMatch(text) ? "formal" : "neutral",
            lengths.Average() <= 12 ? "short" : lengths.Max() - lengths.Min() >= 10 ? "varied" : "balanced",
            contractions);
    }

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex Sentences();
    [GeneratedRegex(@"\p{L}+(?:['’]\p{L}+)?")]
    private static partial Regex Words();
    [GeneratedRegex(@"\b(?:\p{L}+n['’]t|(?:I|you|we|they|he|she|it|that|there)['’](?:m|re|ll|ve|d|s))\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Contractions();
    [GeneratedRegex(@"\b(?:hi|hey|thanks|quick note)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Conversational();
    [GeneratedRegex(@"\b(?:therefore|pursuant|furthermore|accordingly|in accordance)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Formal();
}
