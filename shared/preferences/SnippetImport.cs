using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TypeOn.Preferences;

namespace TypeOn.Snippets;

public sealed record SnippetImportRow(int Row, string? Keyword, Guid? SnippetId, string Code, string? Error)
{
    public bool Accepted => SnippetId.HasValue;

    public override string ToString() => Accepted
        ? $"Row {Row} · {Keyword} · Accepted"
        : $"Row {Row}{(Keyword is null ? "" : $" · {Keyword}")} · {Error}";
}

public sealed record SnippetImportResult(SnippetImportRow[] Rows, Guid? UndoId);

public sealed record SnippetImportReceipt(Guid Id, string Fingerprint, string? Account, Snippet[] Added);

public sealed record SnippetCollection(Snippet[] Snippets, SnippetImportReceipt? LastImport)
{
    public const int Capacity = 100;

    public static SnippetCollection Read(string path)
    {
        using var file = PreferenceFiles.Read<JsonDocument>(path);
        if (file is null)
            return new([], null);
        var root = file.RootElement;
        if (root.ValueKind == JsonValueKind.Array)
            return new(root.Deserialize<Snippet[]>(PreferenceFiles.Json)!, null);
        var saved = root.Deserialize<SnippetCollection>(PreferenceFiles.Json);
        if (saved?.Snippets is null || saved.LastImport is { Added: null })
            throw new InvalidDataException("The snippet collection is invalid.");
        return saved;
    }

    public void Save(string path)
    {
        if (LastImport is null)
            PreferenceFiles.Save(path, Snippets);
        else
            PreferenceFiles.Save(path, this);
    }

    public SnippetCollection? UndoImport(Guid receiptId, string? account)
    {
        if (LastImport is not { } receipt || receipt.Id != receiptId || receipt.Account != account ||
            !receipt.Added.All(Snippets.Contains))
            return null;
        var addedIds = receipt.Added.Select(item => item.Id).ToHashSet();
        return new(Snippets.Where(item => !addedIds.Contains(item.Id)).ToArray(), null);
    }
}

public sealed class SnippetImport
{
    public const int MaximumBytes = 512 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly byte[] bytes;
    private readonly string fingerprint;
    private readonly InputRow[] rows;

    private SnippetImport(byte[] bytes, InputRow[] rows)
    {
        this.bytes = bytes;
        this.rows = rows;
        fingerprint = Convert.ToHexString(SHA256.HashData(bytes));
    }

    public ReadOnlyMemory<byte> FileBytes => bytes;

    public static async Task<SnippetImport> ReadAsync(Stream input, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var part = new byte[8192];
        int count;
        while ((count = await input.ReadAsync(part, cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + count > MaximumBytes)
                throw new InvalidDataException("Choose a JSON file of up to 512 KiB.");
            buffer.Write(part, 0, count);
        }
        return Parse(buffer.ToArray());
    }

    private static SnippetImport Parse(byte[] bytes)
    {
        var payload = bytes.AsMemory(bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0);
        try { StrictUtf8.GetCharCount(payload.Span); }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("Choose a well-formed UTF-8 JSON file.");
        }
        using var file = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 16 });
        var root = file.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
            !root.TryGetProperty("schemaVersion", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out int number) || number != 1 ||
            !root.TryGetProperty("snippets", out var items) || items.ValueKind != JsonValueKind.Array ||
            items.GetArrayLength() is < 1 or > SnippetCollection.Capacity)
            throw new InvalidDataException("Use schemaVersion 1 with an array of one to 100 snippets.");
        return new SnippetImport(bytes, items.EnumerateArray().Select(ReadRow).ToArray());
    }

    private static InputRow ReadRow(JsonElement row)
    {
        try
        {
            if (row.ValueKind == JsonValueKind.Object && row.EnumerateObject().Count() == 3 &&
                ReadString(row, "name", out string name) && ReadString(row, "keyword", out string keyword) &&
                ReadString(row, "template", out string template))
                return new(name.Trim(), keyword.Trim(), template);
        }
        catch (InvalidOperationException)
        {
            // An escaped unpaired surrogate is invalid within an individual record.
        }
        return new(null, null, "Use valid name, keyword, and template strings.");
    }

    private static bool ReadString(JsonElement row, string property, out string value)
    {
        value = row.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString()! : "";
        return value.Length > 0;
    }

    public (SnippetCollection Collection, SnippetImportResult Result) Apply(SnippetCollection collection, string? account)
    {
        var added = new List<Snippet>();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var report = new List<SnippetImportRow>();
        var existing = collection.Snippets.ToDictionary(item => item.Keyword, StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < rows.Length; index++)
        {
            int number = index + 1;
            var row = rows[index];
            if (row.Name is null)
            {
                report.Add(new(number, null, null, "invalid_record", row.Value));
                continue;
            }
            string keyword = row.Keyword!;
            var candidate = new Snippet(Guid.NewGuid(), row.Name, keyword, row.Value, account is null ? 0 : 1);
            try { candidate.Validate(); }
            catch (InvalidDataException error)
            {
                // The report may identify the row but never echoes arbitrary invalid input.
                report.Add(new(number, null, null, "invalid_snippet", error.Message));
                continue;
            }
            if (!claimed.Add(keyword))
                report.Add(new(number, keyword, null, "duplicate_in_file", "A previous row uses this keyword."));
            else if (existing.TryGetValue(keyword, out var saved))
            {
                if (saved.Name == candidate.Name && saved.Template == candidate.Template)
                    report.Add(new(number, keyword, saved.Id, "accepted", null));
                else
                    report.Add(new(number, keyword, null, "keyword_exists", "This collection already uses this keyword."));
            }
            else if (collection.Snippets.Length + added.Count >= SnippetCollection.Capacity)
                report.Add(new(number, keyword, null, "collection_full", "This collection already has 100 snippets."));
            else
            {
                added.Add(candidate);
                report.Add(new(number, keyword, candidate.Id, "accepted", null));
            }
        }
        if (added.Count > 0)
        {
            var newReceipt = new SnippetImportReceipt(Guid.NewGuid(), fingerprint, account, [.. added]);
            return (new([.. collection.Snippets, .. added], newReceipt), new([.. report], newReceipt.Id));
        }
        Guid? undoId = collection.LastImport is { } receipt && receipt.Fingerprint == fingerprint && receipt.Account == account &&
            receipt.Added.All(collection.Snippets.Contains) ? receipt.Id : null;
        return (collection, new([.. report], undoId));
    }

    private sealed record InputRow(string? Name, string? Keyword, string Value);
}
