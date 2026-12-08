using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TypeOn.Snippets;

public sealed record Snippet(Guid Id, string Name, string Keyword, string Template, int Version)
{
    public SnippetTemplate Validate()
    {
        if (Id == Guid.Empty || Name is null || Name.Length > 80 || Name.Trim().Length == 0 ||
            Name.Any(char.IsControl) || Keyword is null || !Regex.IsMatch(Keyword, @"\A[\p{L}\p{Nd}_-]{1,32}\z") || Version < 0)
            throw new InvalidDataException("Enter a name and a keyword of up to 32 letters, numbers, dashes or underscores.");
        return SnippetTemplate.Parse(Template);
    }

    public override string ToString() => $"{Name}  ·  {Keyword}";
}

public sealed record SnippetField(string Name, string[] Choices);

public sealed class SnippetTemplate
{
    private readonly Part[] parts;
    public IReadOnlyList<SnippetField> Fields { get; }

    private SnippetTemplate(Part[] parts, SnippetField[] fields) => (this.parts, Fields) = (parts, fields);

    public static SnippetTemplate Parse(string? template)
    {
        if (string.IsNullOrWhiteSpace(template) || template.Length > 2048 ||
            template.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
            throw new InvalidDataException("Enter a template of up to 2,048 characters.");
        var parts = new List<Part>();
        var fields = new Dictionary<string, SnippetField>(StringComparer.Ordinal);
        var text = new StringBuilder();
        for (int i = 0; i < template.Length;)
        {
            if (AppendEscape(template, text, ref i))
                continue;
            if (!template.AsSpan(i).StartsWith("{{", StringComparison.Ordinal))
            {
                text.Append(template[i++]);
                continue;
            }

            if (text.Length > 0)
            {
                parts.Add(new(text.ToString(), null));
                text.Clear();
            }
            i += 2;
            var tokens = new List<string>();
            bool closed = false;
            while (i < template.Length)
            {
                if (AppendEscape(template, text, ref i))
                    continue;
                if (template.AsSpan(i).StartsWith("}}", StringComparison.Ordinal))
                {
                    i += 2;
                    closed = true;
                    break;
                }
                if (template[i] == '|')
                {
                    tokens.Add(text.ToString().Trim());
                    text.Clear();
                    i++;
                }
                else
                    text.Append(template[i++]);
            }
            tokens.Add(text.ToString().Trim());
            text.Clear();
            string name = tokens[0];
            string[] choices = tokens.Skip(1).ToArray();
            if (!closed || !Regex.IsMatch(name, @"\A[\p{L}\p{Nd}][\p{L}\p{Nd}_ -]{0,31}\z") ||
                choices.Length > 12 || choices.Any(choice => choice.Length is 0 or > 80 || choice.Any(char.IsControl)) ||
                choices.Distinct(StringComparer.Ordinal).Count() != choices.Length || (name == "date" && choices.Length != 0))
                throw new InvalidDataException("Use {{name}}, {{choice|First|Second}}, or {{date}}.");
            if (name != "date")
            {
                if (fields.TryGetValue(name, out var previous) && !previous.Choices.SequenceEqual(choices))
                    throw new InvalidDataException("Use the same choices each time a field appears.");
                fields.TryAdd(name, new(name, choices));
                if (fields.Count > 12)
                    throw new InvalidDataException("Use up to 12 distinct fields.");
            }
            parts.Add(new(null, name));
        }
        if (text.Length > 0)
            parts.Add(new(text.ToString(), null));
        return new([.. parts], [.. fields.Values]);
    }

    public string? Render(IReadOnlyDictionary<string, string> values, DateOnly date, CultureInfo locale)
    {
        foreach (var field in Fields)
        {
            if (!values.TryGetValue(field.Name, out string? value) || string.IsNullOrWhiteSpace(value) ||
                value.Length > 256 || value.Any(char.IsControl) ||
                (field.Choices.Length > 0 && !field.Choices.Contains(value, StringComparer.Ordinal)))
                return null;
        }
        var output = new StringBuilder();
        foreach (var part in parts)
        {
            output.Append(part.Field is null ? part.Text : part.Field == "date" ? date.ToString("d", locale) : values[part.Field]);
            if (output.Length > 4096)
                return null;
        }
        return output.ToString();
    }

    private static bool AppendEscape(string text, StringBuilder output, ref int i)
    {
        if (text[i] != '\\' || i + 1 >= text.Length || text[i + 1] is not ('\\' or '{' or '}' or '|'))
            return false;
        output.Append(text[i + 1]);
        i += 2;
        return true;
    }

    private sealed record Part(string? Text, string? Field);
}

public sealed record SnippetGroup(string Id, bool CanEdit, Snippet[] Snippets)
{
    public override string ToString() => Id;
}

public sealed record SnippetCatalog(string Account, SnippetGroup[] Groups);
