using System.Text.Json;
using System.Text.Json.Serialization;

namespace WritingAssistant.Badge;

internal sealed class BadgeAnchors
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<BadgeCorner>(allowIntegerValues: false) },
    };

    private readonly string path;
    private readonly Dictionary<string, BadgeCorner> corners = new(StringComparer.OrdinalIgnoreCase);

    internal BadgeAnchors(string path)
    {
        this.path = Path.GetFullPath(path);
        try
        {
            if (File.Exists(this.path) && JsonSerializer.Deserialize<Dictionary<string, BadgeCorner>>(
                    File.ReadAllText(this.path), Json) is { } saved)
            {
                foreach (var entry in saved)
                    corners[entry.Key] = entry.Value;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal BadgeCorner Get(string executable) => corners.GetValueOrDefault(executable, BadgeCorner.TopRight);

    internal bool Save(string executable, BadgeCorner corner)
    {
        if (Get(executable) == corner)
            return true;

        var updated = new Dictionary<string, BadgeCorner>(corners, StringComparer.OrdinalIgnoreCase)
        {
            [executable] = corner,
        };
        string folder = Path.GetDirectoryName(path)!;
        string temp = Path.Combine(folder, $".anchors-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(folder);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(stream, updated, Json);
            File.Move(temp, path, overwrite: true);
            corners[executable] = corner;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }
}
