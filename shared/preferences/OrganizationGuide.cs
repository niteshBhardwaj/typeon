using System.Text.RegularExpressions;
using TypeOn.Preferences;

namespace TypeOn.Guides;

public sealed record StyleRule(string Id, string Term, string Replacement, string Locale,
    bool MatchCase, int Priority, string Explanation);

public sealed record BrandProfile(string Name, string[] Preferred, string[] Discouraged);

public sealed record GuidePack(StyleRule[] Rules, BrandProfile? Brand)
{
    private static readonly Regex Term = new(@"\A\p{L}[\p{L}\p{M}]*(?:['’]\p{L}[\p{L}\p{M}]*)*(?: \p{L}[\p{L}\p{M}]*(?:['’]\p{L}[\p{L}\p{M}]*)*){0,4}\z");
    private static readonly string[] Tones = ["Direct", "Urgent", "Appreciative"];

    private static bool Text(string? value, int limit) => value is not null && value.Length <= limit &&
        !string.IsNullOrWhiteSpace(value) && value.Trim() == value && !value.Any(char.IsControl);

    public void Validate()
    {
        if (Rules is null || Rules.Length > 64)
            throw new InvalidDataException("Use up to 64 style rules.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            if (rule is null || !PreferenceAccount.ValidId(rule.Id) || !ids.Add(rule.Id) || !Text(rule.Term, 80) ||
                !Term.IsMatch(rule.Term) || !Text(rule.Replacement, 120) || rule.Term == rule.Replacement ||
                !Text(rule.Explanation, 220) || rule.Priority is < 0 or > 100 ||
                !(rule.Locale is "en" or "fr" or "es" || PreferenceState.Dialects.Any(option => option.Locale == rule.Locale)))
                throw new InvalidDataException("Use unique rule IDs, a term of up to five words, a replacement, a supported locale, a priority from 0 to 100 and an explanation.");
        }
        if (Brand is { } brand &&
            (!Text(brand.Name, 80) || brand.Preferred is null || brand.Discouraged is null ||
                brand.Preferred.Length + brand.Discouraged.Length is < 1 or > 3 ||
                brand.Preferred.Concat(brand.Discouraged).Any(label => !Tones.Contains(label)) ||
                brand.Preferred.Concat(brand.Discouraged).Distinct().Count() != brand.Preferred.Length + brand.Discouraged.Length))
            throw new InvalidDataException("Choose distinct preferred or discouraged tones from Direct, Urgent and Appreciative.");
    }
}

public sealed record OrganizationGuide(string Organization, string Group, long Version, GuidePack Pack);
public sealed record GuideAccess(string Account, string Organization, string Group, bool CanPublish, OrganizationGuide? Guide);
public sealed record GuidePublication(long ExpectedVersion, GuidePack Pack);
public sealed record GuideRollback(long ExpectedVersion, long RestoreVersion);
public sealed record GuideVersion(long Version, long? RestoredFrom, DateTimeOffset PublishedAt);
