using System.Buffers.Text;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WritingAssistant.Engine;

internal sealed class SelectionDraft(string selection, (int Start, int Length)[] spans, Action<string> report)
{
    // Allow up to six JSON characters per UTF-16 code unit plus the paragraph metadata.
    private const int MaxLength = MultilingualWriting.ParagraphCountLimit * (4096 * 6 + 128);
    private readonly StringBuilder json = new();
    private long lastReport;
    private string? previous;
    private bool exceededLimit;

    public void Append(string delta)
    {
        if (exceededLimit)
            return;
        if (delta.Length > MaxLength - json.Length)
        {
            exceededLimit = true;
            return;
        }
        json.Append(delta);
        if (lastReport != 0 && Stopwatch.GetElapsedTime(lastReport) < TimeSpan.FromMilliseconds(40))
            return;
        if (Project(json.ToString(), selection, spans) is { } draft && draft != previous)
        {
            previous = draft;
            lastReport = Stopwatch.GetTimestamp();
            report(draft);
        }
    }

    internal static string? Project(string json, string selection, (int Start, int Length)[] spans)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(utf8, isFinalBlock: false, state: default);
        var draft = new StringBuilder();
        int next = 0;
        try
        {
            if (!Read(ref reader, JsonTokenType.StartObject) ||
                !Read(ref reader, JsonTokenType.PropertyName, "paragraphs"u8) ||
                !Read(ref reader, JsonTokenType.StartArray))
                return null;

            for (int i = 0; i < spans.Length; i++)
            {
                if (!Read(ref reader, JsonTokenType.StartObject) ||
                    !Read(ref reader, JsonTokenType.PropertyName, "number"u8) ||
                    !Read(ref reader, JsonTokenType.Number) || !reader.TryGetInt32(out int number) || number != i + 1 ||
                    !Read(ref reader, JsonTokenType.PropertyName, "text"u8))
                    break;

                int startOfString = (int)reader.BytesConsumed;
                bool complete = reader.Read();
                string? text = complete
                    ? reader.TokenType == JsonTokenType.String ? reader.GetString() : null
                    : ReadPartialString(utf8.AsSpan(startOfString));
                if (string.IsNullOrWhiteSpace(text) || text.Length > 4096 ||
                    text.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029'))
                    break;

                var (start, length) = spans[i];
                draft.Append(selection, next, start - next).Append(text);
                next = start + length;
                if (!complete || !Read(ref reader, JsonTokenType.EndObject))
                    break;
            }
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return null;
        }
        return draft.Length == 0 ? null : draft.ToString();
    }

    private static bool Read(ref Utf8JsonReader reader, JsonTokenType type, ReadOnlySpan<byte> name = default) =>
        reader.Read() && reader.TokenType == type && (name.IsEmpty || reader.ValueTextEquals(name));

    private static string? ReadPartialString(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty && bytes[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
            bytes = bytes[1..];
        if (bytes.IsEmpty || bytes[0] != (byte)'"')
            return null;

        int end = 1;
        while (end < bytes.Length)
        {
            if (bytes[end] == (byte)'\\')
            {
                if (end + 1 == bytes.Length)
                    break;
                if (bytes[end + 1] != (byte)'u')
                {
                    end += 2;
                    continue;
                }
                if (!ReadEscape(bytes[end..], out char code) || char.IsLowSurrogate(code))
                    break;
                if (char.IsHighSurrogate(code))
                {
                    if (!ReadEscape(bytes[(end + 6)..], out char low) || !char.IsLowSurrogate(low))
                        break;
                    end += 6;
                }
                end += 6;
            }
            else if (bytes[end] is (byte)'"' or < 0x20)
                break;
            else
                end++;
        }
        if (end == 1)
            return null;

        // Close only the complete UTF-8 characters and escape sequences for JSON decoding.
        byte[] quoted = new byte[end + 1];
        bytes[..end].CopyTo(quoted);
        quoted[end] = (byte)'"';
        return JsonSerializer.Deserialize<string>(quoted);
    }

    private static bool ReadEscape(ReadOnlySpan<byte> bytes, out char code)
    {
        code = default;
        if (bytes.Length < 6 || bytes[0] != (byte)'\\' || bytes[1] != (byte)'u' ||
            !Utf8Parser.TryParse(bytes.Slice(2, 4), out ushort value, out int consumed, 'X') || consumed != 4)
            return false;
        code = (char)value;
        return true;
    }
}
