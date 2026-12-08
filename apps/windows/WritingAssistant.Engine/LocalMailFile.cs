using System.Globalization;
using System.Net.Mail;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace WritingAssistant.Engine;

public sealed record LocalMailMessage(string Fingerprint, string From, string Subject, string Body, bool Automated);

public static class LocalMailFile
{
    public const int FileLimit = 512 * 1024;
    private const int HeaderLimit = 16 * 1024;
    private const int BodyLimit = 64 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly Encoding Ascii = Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback,
        DecoderFallback.ExceptionFallback);
    private static readonly Regex EncodedHeader = new(@"=\?([A-Za-z0-9-]+)\?([bBqQ])\?([^?\s]+)\?=",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly HashSet<string> SingleHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "From", "Subject", "Content-Type", "Content-Disposition", "Content-Transfer-Encoding",
        "Auto-Submitted", "List-Id", "Precedence",
    };

    public static async Task<LocalMailMessage> Read(string path, CancellationToken token = default)
    {
        if (!Path.GetExtension(path).Equals(".eml", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose an .eml message file.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length > FileLimit)
            throw new InvalidDataException("Message files must be 512 KB or smaller.");
        var data = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(data, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        try
        {
            var raw = Encoding.Latin1.GetString(data).Replace("\r\n", "\n", StringComparison.Ordinal);
            var root = Split(raw);
            if (!MailAddress.TryCreate(DecodeHeader(root.Headers.GetValueOrDefault("From", "")), out var sender))
                throw new FormatException("Missing or unsupported sender.");
            string subject = DecodeHeader(root.Headers.GetValueOrDefault("Subject", "")).Trim();
            string? body = PlainBody(root, 0);
            if (string.IsNullOrWhiteSpace(body))
                throw new InvalidDataException("This message has no supported plain-text body.");
            if (body.Length > BodyLimit)
                throw new InvalidDataException("The plain-text body exceeds 65,536 characters.");
            var headers = root.Headers;
            bool automated = headers.TryGetValue("Auto-Submitted", out var submitted) &&
                !submitted.Split(';', 2)[0].Trim().Equals("no", StringComparison.OrdinalIgnoreCase) ||
                headers.ContainsKey("List-Id") ||
                headers.GetValueOrDefault("Precedence", "").ToLowerInvariant() is "bulk" or "junk" or "list" ||
                sender.User.ToLowerInvariant() is "no-reply" or "noreply" or "do-not-reply" or "donotreply" or "mailer-daemon";
            token.ThrowIfCancellationRequested();
            return new(Convert.ToHexString(SHA256.HashData(data)), sender.Address,
                subject.Length == 0 ? "(No subject)" : subject, body, automated);
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        {
            throw new InvalidDataException("The message is damaged or uses an unsupported encoding.", error);
        }
    }

    private static Part Split(string raw)
    {
        int end = raw.IndexOf("\n\n", StringComparison.Ordinal);
        if (end is < 0 or > HeaderLimit)
            throw new FormatException("Missing or oversized mail headers.");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? name = null;
        var value = new StringBuilder();
        foreach (string line in raw[..end].Split('\n'))
        {
            if (line.Length > 0 && line[0] is ' ' or '\t')
            {
                if (name is null) throw new FormatException("Unexpected header continuation.");
                value.Append(' ').Append(line.Trim());
                continue;
            }
            FinishHeader();
            int colon = line.IndexOf(':');
            if (colon <= 0 || line[..colon].Any(character => !char.IsAsciiLetterOrDigit(character) && character != '-'))
                throw new FormatException("Invalid header.");
            name = line[..colon];
            value.Clear().Append(line.AsSpan(colon + 1).Trim());
        }
        FinishHeader();
        return new(headers, raw[(end + 2)..]);

        void FinishHeader()
        {
            if (name is not null && SingleHeaders.Contains(name) &&
                !headers.TryAdd(name, SafeText(value.ToString())))
                throw new FormatException("Ambiguous message headers.");
        }
    }

    private static string? PlainBody(Part part, int depth)
    {
        if (depth > 4) throw new FormatException("Too many nested MIME sections.");
        var type = new ContentType(part.Headers.GetValueOrDefault("Content-Type", "text/plain"));
        if (part.Headers.TryGetValue("Content-Disposition", out string? disposition) &&
            new ContentDisposition(disposition) is { } format &&
            (!format.DispositionType.Equals("inline", StringComparison.OrdinalIgnoreCase) || format.FileName is not null) ||
            type.Name is not null)
            return null;
        switch (type.MediaType.ToLowerInvariant())
        {
            case "text/plain":
                return SafeText(Decode(part.Body, part.Headers.GetValueOrDefault("Content-Transfer-Encoding", "7bit"), type.CharSet));
            case "multipart/alternative":
            case "multipart/mixed":
                if (type.Boundary is not { Length: > 0 and <= 70 } boundary)
                    throw new FormatException("Missing MIME boundary.");
                foreach (var child in Sections(part.Body, boundary))
                {
                    if (PlainBody(Split(child), depth + 1) is { } plain) return plain;
                }
                return null;
            default:
                return null;
        }
    }

    private static List<string> Sections(string body, string boundary)
    {
        var sections = new List<string>();
        string delimiter = "--" + boundary;
        string end = delimiter + "--";
        int start = -1;
        for (int lineStart = 0; lineStart < body.Length;)
        {
            int lineEnd = body.IndexOf('\n', lineStart);
            if (lineEnd < 0) lineEnd = body.Length;
            var line = body.AsSpan(lineStart, lineEnd - lineStart).TrimEnd(" \t");
            if (line.SequenceEqual(delimiter) || line.SequenceEqual(end))
            {
                if (start >= 0)
                {
                    if (sections.Count >= 64) throw new FormatException("Too many MIME sections.");
                    sections.Add(body[start..lineStart]);
                }
                if (line.SequenceEqual(end)) return sections;
                start = lineEnd + 1;
            }
            lineStart = lineEnd + 1;
        }
        throw new FormatException("The final MIME boundary is missing.");
    }

    private static string DecodeHeader(string value)
    {
        string decoded = EncodedHeader.Replace(value, match =>
        {
            bool quoted = match.Groups[2].Value.Equals("q", StringComparison.OrdinalIgnoreCase);
            string content = match.Groups[3].Value;
            return Decode(quoted ? content.Replace('_', ' ') : content, quoted ? "quoted-printable" : "base64",
                match.Groups[1].Value);
        });
        return SafeText(decoded, header: true);
    }

    private static string Decode(string transport, string transfer, string? charset)
    {
        Encoding encoding = charset?.ToLowerInvariant() switch
        {
            null or "" or "us-ascii" or "ascii" => Ascii,
            "utf-8" or "utf8" => Utf8,
            "iso-8859-1" => Encoding.Latin1,
            _ => throw new FormatException("Unsupported character set."),
        };
        byte[] bytes = transfer.ToLowerInvariant() switch
        {
            "7bit" or "8bit" => Encoding.Latin1.GetBytes(transport),
            "base64" => Convert.FromBase64String(transport),
            "quoted-printable" => QuotedPrintable(transport),
            _ => throw new FormatException("Unsupported transfer encoding."),
        };
        return encoding.GetString(bytes);
    }

    private static byte[] QuotedPrintable(string input)
    {
        using var decoded = new MemoryStream(input.Length);
        for (int index = 0; index < input.Length; index++)
        {
            char character = input[index];
            if (character != '=')
            {
                decoded.WriteByte((byte)character);
                continue;
            }
            if (index + 1 < input.Length && input[index + 1] == '\n')
            {
                index++;
                continue;
            }
            if (index + 2 >= input.Length || !byte.TryParse(input.AsSpan(index + 1, 2), NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture, out byte value))
                throw new FormatException("Invalid quoted-printable byte.");
            decoded.WriteByte(value);
            index += 2;
        }
        return decoded.ToArray();
    }

    private static string SafeText(string value, bool header = false)
    {
        if (value.Any(character => char.IsControl(character) && !(character == '\t' ||
            !header && character is '\n' or '\r')))
            throw new FormatException("Unsupported control characters.");
        return value;
    }

    private sealed record Part(Dictionary<string, string> Headers, string Body);
}
