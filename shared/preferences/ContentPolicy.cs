using System.Globalization;
using System.Text.RegularExpressions;

namespace TypeOn.Preferences;

[Flags]
public enum SensitiveData { None = 0, Email = 1, Phone = 2, PaymentCard = 4, UsSsn = 8 }

public sealed class DomainExclusions
{
    public static DomainExclusions Empty { get; } = new([]);
    private readonly string[] entries;

    public DomainExclusions(IEnumerable<string> rules)
    {
        entries = rules.Select(NormalizeRule).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (entries.Length > 512)
            throw new ArgumentException("Too many domain exclusions.");
    }

    public IReadOnlyList<string> Entries => entries;
    public bool Active => entries.Length != 0;

    public bool Allows(string[]? documentHosts) => !Active ||
        documentHosts is { Length: > 0 } && documentHosts.All(host => !entries.Any(rule =>
            rule.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(rule[1..], StringComparison.Ordinal) :
            host.Equals(rule, StringComparison.Ordinal)));

    public static string? DocumentHost(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0)
            return null;
        try { return CanonicalHost(uri.IdnHost); }
        catch (ArgumentException) { return null; }
    }

    private static string NormalizeRule(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string rule = value.Trim();
        return rule.StartsWith("*.", StringComparison.Ordinal) ? "*." + CanonicalHost(rule[2..]) : CanonicalHost(rule);
    }

    private static string CanonicalHost(string value)
    {
        string host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value).TrimEnd('.').ToLowerInvariant();
        if (host is not { Length: > 0 and <= 253 } ||
            !Regex.IsMatch(host, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)*\z"))
            throw new ArgumentException("Enter a domain name without a protocol, port or path.");
        return host;
    }
}

public readonly record struct MaskedRange(int Start, int End);

public sealed record RedactedText(string Text, MaskedRange[] Ranges)
{
    public bool Intersects(int start, int end) => Ranges.Any(range => start < range.End && end > range.Start);
}

public static class ContentRedaction
{
    public const SensitiveData All = SensitiveData.Email | SensitiveData.Phone | SensitiveData.PaymentCard | SensitiveData.UsSsn;
    public const char Mask = '\u2588';
    private const string Email = @"[\p{L}\p{N}!#$%&'*+/=?^_`{|}~.-]+@[\p{L}\p{N}-]+(?:\.[\p{L}\p{N}-]+)+";
    private const string Phone = @"(?<![\p{L}\p{N}])(?:\+[1-9](?:[ .-]?[0-9]){7,14}|(?:\+?1[ .-]?)?(?:\([0-9]{3}\)[ .-]?|[0-9]{3}[ .-]?)[0-9]{3}[ .-]?[0-9]{4})(?![\p{L}\p{N}])";
    private const string Card = @"(?<![0-9])(?:[0-9][ \-\u00a0]?){12,18}[0-9](?![ \-\u00a0]?[0-9])";
    private const string Ssn = @"(?<![0-9])[0-9]{3}-[0-9]{2}-[0-9]{4}(?![0-9])";
    private static readonly (SensitiveData Kind, Regex Pattern)[] Patterns =
    [
        (SensitiveData.Email, Build(Email)), (SensitiveData.Phone, Build(Phone)),
        (SensitiveData.PaymentCard, Build(Card)), (SensitiveData.UsSsn, Build(Ssn)),
    ];

    public static RedactedText Apply(string text, SensitiveData policy)
    {
        if (policy == SensitiveData.None)
            return new(text, []);
        var marked = new bool[text.Length];
        foreach (var (kind, pattern) in Patterns)
        {
            if ((policy & kind) == 0)
                continue;
            try
            {
                foreach (Match match in pattern.Matches(text))
                    marked.AsSpan(match.Index, match.Length).Fill(true);
            }
            catch (RegexMatchTimeoutException)
            {
                Array.Fill(marked, true);
                break;
            }
        }
        char[]? masked = null;
        var ranges = new List<MaskedRange>();
        for (int index = 0; index < marked.Length;)
        {
            if (!marked[index])
            {
                index++;
                continue;
            }
            int start = index;
            while (index < marked.Length && marked[index])
                index++;
            masked ??= text.ToCharArray();
            masked.AsSpan(start, index - start).Fill(Mask);
            ranges.Add(new(start, index));
        }
        return new(masked is null ? text : new(masked), [.. ranges]);
    }

    private static Regex Build(string pattern) => new(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(40));
}
