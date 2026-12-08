using System.Text.RegularExpressions;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public enum MailLabel { NeedsReply, FollowUp }
public enum MailNotice { Cue, Label }

public sealed record MailReviewSuggestion(MailLabel Label, string Cue)
{
    public string LabelText => Label == MailLabel.NeedsReply ? "Needs reply" : "Follow up";
}

public static class LocalMailReview
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex QuoteHeader = new(@"\A(?:on .{1,500} wrote:|-{2,}\s*(?:original message|forwarded message)\s*-{2,})\z", Options);
    private static readonly Regex NoReply = new(
        @"\b(?:no (?:reply|response|action) (?:is )?(?:needed|required|necessary)|do not reply|don't reply|no need to (?:reply|respond|take action))\b", Options);
    private static readonly Regex FollowUp = new(
        @"(?:\A|[.!?]\s+)(?:(?:i(?:'m|’m| am)|we(?:'re|’re| are))\s+)?(?:just\s+)?(?:following up (?:on|about)|checking in on)\s+\p{L}", Options);
    private static readonly Regex Reply = new(
        @"(?:\A|[.!?]\s+)(?:(?:could|can|would|will) you (?:please )?|please )(?:reply|respond|confirm|send|share|approve|review|let me know)\b",
        Options);

    public static MailReviewSuggestion? Evaluate(LocalMailMessage message)
    {
        if (message.Automated || NoReply.IsMatch(message.Subject))
            return null;
        bool followUp = false;
        bool reply = false;
        foreach (string line in message.Body.Split('\n'))
        {
            string current = line.Trim();
            if (current == "--" || QuoteHeader.IsMatch(current))
                break;
            if (current.StartsWith('>')) continue;
            if (NoReply.IsMatch(current)) return null;
            followUp |= FollowUp.IsMatch(current);
            reply |= Reply.IsMatch(current);
        }
        if (followUp) return new(MailLabel.FollowUp, "This message follows up on an earlier request.");
        if (reply) return new(MailLabel.NeedsReply, "The sender asks for a response or action.");
        return null;
    }
}

public sealed class MailReviewDismissals
{
    private const int Limit = 1024;
    private readonly string file;
    private Entry[] entries;

    public MailReviewDismissals(string profileDirectory)
    {
        file = Path.Combine(profileDirectory, "mail-dismissals.json");
        entries = PreferenceFiles.Read<Entry[]>(file) ?? [];
        if (entries.Length > Limit || entries.Any(entry => entry is null || !ValidFingerprint(entry.Fingerprint) ||
            !Enum.IsDefined(entry.Notice)))
            throw new InvalidDataException("The saved mail dismissals are invalid.");
    }

    public bool IsDismissed(LocalMailMessage message, MailNotice notice) =>
        entries.Contains(new Entry(message.Fingerprint, notice));

    public void Dismiss(LocalMailMessage message, MailNotice notice)
    {
        var entry = new Entry(message.Fingerprint, notice);
        if (!ValidFingerprint(entry.Fingerprint) || !Enum.IsDefined(notice))
            throw new ArgumentException("Invalid mail dismissal.");
        if (entries.Contains(entry)) return;
        Entry[] next = [.. entries.TakeLast(Limit - 1), entry];
        PreferenceFiles.Save(file, next);
        entries = next;
    }

    private static bool ValidFingerprint(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
    private sealed record Entry(string Fingerprint, MailNotice Notice);
}
