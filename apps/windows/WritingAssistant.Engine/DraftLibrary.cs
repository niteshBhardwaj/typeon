using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public sealed record DraftVersion(long Number, DateTimeOffset SavedAt, string Text);

public sealed record SavedDraft(Guid Id, string Title, DraftVersion[] Versions)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DraftVersion Current => Versions[^1];
}

public sealed class DraftLibrary(string directory)
{
    public const int MaxLength = 32_768;
    public const int MaxTitleLength = 100;
    private const int VersionLimit = 20;
    private const int DraftFileLimit = VersionLimit * MaxLength * 6 + 16_384;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    public IReadOnlyList<SavedDraft> List(out int unavailable)
    {
        unavailable = 0;
        if (!Directory.Exists(directory))
            return [];

        var drafts = new List<SavedDraft>();
        foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out Guid id))
                continue;
            try
            {
                if (Read(id) is { } draft)
                    drafts.Add(draft);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or
                UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                unavailable++;
            }
        }
        return drafts.OrderByDescending(draft => draft.Current.SavedAt).ToArray();
    }

    public SavedDraft? Read(Guid id)
    {
        try
        {
            using var stream = new FileStream(PathFor(id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > DraftFileLimit)
                throw new InvalidDataException("The saved draft exceeds the library limit.");
            var draft = System.Text.Json.JsonSerializer.Deserialize<SavedDraft>(stream, PreferenceFiles.Json);
            if (draft is null || draft.Id != id || !ValidTitle(draft.Title) ||
                draft.Versions is not { Length: > 0 and <= VersionLimit })
                throw new InvalidDataException("The saved draft has an invalid format.");

            long previous = 0;
            foreach (var version in draft.Versions)
            {
                if (version is null || version.Number <= previous || version.Text is null || version.Text.Length > MaxLength)
                    throw new InvalidDataException("The draft version history is invalid.");
                ValidateText(version.Text);
                previous = version.Number;
            }
            return draft;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public SavedDraft Save(string title, string text, SavedDraft? basis = null)
    {
        title = title.Trim();
        if (!ValidTitle(title))
            throw new InvalidDataException($"Enter a title between 1 and {MaxTitleLength} characters.");
        ValidateText(text);

        Guid id = basis?.Id ?? Guid.NewGuid();
        Directory.CreateDirectory(directory);
        using var lease = new FileStream(Path.Combine(directory, "write.lock"), FileMode.OpenOrCreate,
            FileAccess.Write, FileShare.None);
        var latest = Read(id);
        // A restored copy may have the same revision number but different contents.
        if (latest?.Current != basis?.Current || latest?.Title != basis?.Title)
            throw new InvalidDataException("This draft was changed elsewhere. Save a copy or reopen the latest version.");
        if (latest is not null && latest.Current.Text == text && latest.Title == title)
            return latest;
        if (latest?.Current.Number == long.MaxValue)
            throw new InvalidDataException("This draft cannot hold another revision. Save a copy to continue editing.");

        var version = new DraftVersion((latest?.Current.Number ?? 0) + 1, DateTimeOffset.UtcNow, text);
        var saved = new SavedDraft(id, title, latest is null ? [version] : [.. latest.Versions.TakeLast(VersionLimit - 1), version]);
        PreferenceFiles.Save(PathFor(id), saved);
        return saved;
    }

    public static string Import(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxLength * 3 + 3)
            throw TooLong();
        var buffer = new byte[(int)file.Length];
        file.ReadExactly(buffer);
        ReadOnlySpan<byte> bytes = buffer;
        string text;
        try
        {
            text = bytes switch
            {
                _ when bytes.StartsWith(Encoding.UTF8.Preamble) => Utf8.GetString(bytes[3..]),
                _ when bytes.StartsWith(Encoding.Unicode.Preamble) => new UnicodeEncoding(false, false, true).GetString(bytes[2..]),
                _ when bytes.StartsWith(Encoding.BigEndianUnicode.Preamble) => new UnicodeEncoding(true, false, true).GetString(bytes[2..]),
                _ => Utf8.GetString(bytes)
            };
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("Choose a UTF-8 text file or a UTF-16 text file with an encoding marker.");
        }
        ValidateText(text);
        return text;
    }

    public static void Export(string path, string text)
    {
        ValidateText(text);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(Utf8.GetBytes(text));
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string PathFor(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");

    private static bool ValidTitle(string? title) =>
        title is { Length: > 0 and <= MaxTitleLength } && !string.IsNullOrWhiteSpace(title) && !title.Any(char.IsControl);

    public static void ValidateText(string text)
    {
        if (text.Length > MaxLength)
            throw TooLong();
        if (text.Contains('\0'))
            throw new InvalidDataException("This draft contains unsupported binary data.");
        try
        {
            Utf8.GetByteCount(text);
        }
        catch (EncoderFallbackException)
        {
            throw new InvalidDataException("This draft contains invalid Unicode text.");
        }
    }

    private static InvalidDataException TooLong() => new($"Saved drafts can contain up to {MaxLength:N0} UTF-16 characters.");
}

public readonly partial record struct DraftMetrics(int Words, int Characters, int Paragraphs)
{
    public static DraftMetrics Measure(string text)
    {
        int paragraphs = 0;
        bool inParagraph = false;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            bool hasText = !line.IsWhiteSpace();
            if (hasText && !inParagraph)
                paragraphs++;
            inParagraph = hasText;
        }
        // CRLF is already one grapheme. Walk the span without allocating a
        // normalized copy or an array of every character boundary.
        int characters = 0;
        var remaining = text.AsSpan();
        while (!remaining.IsEmpty)
        {
            remaining = remaining[StringInfo.GetNextTextElementLength(remaining)..];
            characters++;
        }
        return new(Word().Count(text), characters, paragraphs);
    }

    [GeneratedRegex(@"[\p{L}\p{N}][\p{L}\p{N}\p{M}]*(?:['’\-][\p{L}\p{N}][\p{L}\p{N}\p{M}]*)*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
