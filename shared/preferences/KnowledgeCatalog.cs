using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TypeOn.Preferences;

public sealed record KnowledgeTerm(string Id, string Term, string[] Aliases, bool MatchCase,
    string Definition, string List, string? Link = null, string? Contact = null, DateTimeOffset? ExpiresAt = null)
{
    internal void Validate()
    {
        if (!PreferenceAccount.ValidId(Id) || !Label(Term) || Aliases is null || Aliases.Length > 8 ||
            Aliases.Any(alias => !Label(alias)) || !Field(Definition, 800) || !Field(List, 60) ||
            (Contact is not null && !Field(Contact, 120)) || (Link is not null && !SafeLink(Link)))
            throw new InvalidDataException("A term has an invalid name, alias, definition, list, link or contact.");
        var comparer = MatchCase ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        if (Aliases.Append(Term).Select(name => name.Normalize()).Distinct(comparer).Count() != Aliases.Length + 1)
            throw new InvalidDataException("A term repeats a name or alias.");
    }

    private static bool Label(string value) => Field(value, 80) && value.EnumerateRunes().Any(Rune.IsLetterOrDigit);

    private static bool Field(string value, int limit) => !string.IsNullOrWhiteSpace(value) && value.Length <= limit &&
        value == value.Trim() && !value.Any(char.IsControl);

    public static bool SafeLink(string value) => value.Length <= 500 &&
        Uri.TryCreate(value, UriKind.Absolute, out var url) && url.Scheme == "https" &&
        url.Host.Length != 0 && url.UserInfo.Length == 0 && !value.Any(char.IsControl) && !value.Contains('\\');
}

public sealed record KnowledgeCatalog(string Account, string Organization, string Group, long Version,
    DateTimeOffset CheckedAt, KnowledgeTerm[] Terms)
{
    public static void ValidateTerms(KnowledgeTerm[] terms)
    {
        if (terms is null || terms.Length > 120)
            throw new InvalidDataException("A catalog can hold up to 120 terms.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var term in terms)
        {
            if (term is null || !ids.Add(term.Id))
                throw new InvalidDataException("Term IDs must be unique.");
            term.Validate();
        }
        if (JsonSerializer.SerializeToUtf8Bytes(terms, PreferenceFiles.Json).Length > 240 * 1024)
            throw new InvalidDataException("The term catalog is too large.");
    }

    public KnowledgeTerm[] Match(string text)
    {
        const string word = @"[\p{L}\p{M}\p{N}_]";
        var names = Terms.SelectMany(term => term.Aliases.Prepend(term.Term).Select(name => (Name: name.Normalize(), Term: term))).ToArray();
        var options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        string content = text.Normalize();
        var found = new Dictionary<string, (KnowledgeTerm Term, int Start)>(StringComparer.Ordinal);
        foreach (var group in names.GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (Match match in Regex.Matches(content, $@"(?<!{word}){Regex.Escape(group.Key)}(?!{word})", options))
            {
                var candidates = group.Where(item => !item.Term.MatchCase || item.Name == match.Value)
                    .Select(item => item.Term).DistinctBy(term => term.Id).Take(2).ToArray();
                if (candidates.Length == 1 &&
                    (!found.TryGetValue(candidates[0].Id, out var previous) || match.Index < previous.Start))
                    found[candidates[0].Id] = (candidates[0], match.Index);
            }
        }
        return found.Values.OrderBy(item => item.Start).ThenBy(item => item.Term.Id, StringComparer.Ordinal)
            .Take(30).Select(item => item.Term).ToArray();
    }
}

public sealed record KnowledgeImport(long? ExpectedVersion, KnowledgeTerm[] Terms);
public sealed record KnowledgeRemoval(long? ExpectedVersion, string Id);
