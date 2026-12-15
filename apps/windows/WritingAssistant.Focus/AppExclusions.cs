using System.Text.Json;

namespace WritingAssistant.Focus;

public sealed class AppExclusions(string path)
{
    private readonly string file = Path.GetFullPath(path);

    public static bool ContainsExecutable(ReadOnlySpan<string> entries, string executable)
    {
        foreach (string entry in entries)
        {
            var name = entry.AsSpan().Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name = name[..^4];
            if (name.Equals(executable, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static string ExecutableName(string entry)
    {
        string name = entry.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }

    public static string[] Normalize(IEnumerable<string> entries) => entries.Select(entry => entry.Trim())
        .Where(name => ExecutableName(name).Length != 0).DistinctBy(ExecutableName, StringComparer.OrdinalIgnoreCase)
        .Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public bool TryLoad(out string[] entries)
    {
        entries = [];
        try
        {
            using var stream = File.OpenRead(file);
            if (JsonSerializer.Deserialize<string[]>(stream) is not { } saved || saved.Any(name => name is null))
                return false;

            entries = Normalize(saved);
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    public bool TrySave(IEnumerable<string> entries)
    {
        string folder = Path.GetDirectoryName(file)!;
        string temporary = Path.Combine(folder, $".exclusions-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(folder);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, Normalize(entries));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
