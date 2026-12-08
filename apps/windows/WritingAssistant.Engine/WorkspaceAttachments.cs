using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WritingAssistant.Engine;

public sealed record WorkspaceAttachment(Guid Id, string Name, string Text, long Bytes, string Coverage)
{
    public override string ToString() => Name;
}

public static class WorkspaceAttachments
{
    public const int FileLimit = 512 * 1024;
    public const int TextLimit = 64 * 1024;
    public const int CountLimit = 4;
    private const int XmlLimit = 2 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace StrictWord = "http://purl.oclc.org/ooxml/wordprocessingml/main";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static async Task<WorkspaceAttachment> Read(string path, CancellationToken cancellationToken = default)
    {
        string name = Path.GetFileName(path);
        string extension = Path.GetExtension(name).ToLowerInvariant();
        if (extension is not (".txt" or ".md" or ".docx"))
            throw new InvalidDataException("Choose a .txt, .md or .docx file.");
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            if (stream.Length > FileLimit)
                throw new AttachmentTooLarge();
            using var file = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (file.Length + read > FileLimit)
                    throw new AttachmentTooLarge();
                file.Write(buffer, 0, read);
            }
            cancellationToken.ThrowIfCancellationRequested();
            file.Position = 0;
            bool docx = extension == ".docx";
            string text = docx ? ReadWord(file) : ReadText(file);
            if (text.Length > TextLimit)
                throw new AttachmentTooLarge();
            if (string.IsNullOrWhiteSpace(text) || text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
                throw new InvalidDataException("The file does not contain usable text.");
            cancellationToken.ThrowIfCancellationRequested();
            return new(Guid.NewGuid(), name, text, file.Length, docx
                ? "Word body text only. Headers, comments, tracked deletions, embedded objects and images are excluded."
                : "Full UTF-8 text");
        }
        catch (AttachmentTooLarge)
        {
            throw new InvalidDataException("The file is too large. Use up to 512 KB per file and 65,536 extracted characters.");
        }
        catch (Exception error) when (error is XmlException or DecoderFallbackException or InvalidDataException &&
            error.Message != "The file does not contain usable text.")
        {
            throw new InvalidDataException($"The {extension} file is damaged or has an unsupported encoding.", error);
        }
    }

    private static string ReadText(MemoryStream file)
    {
        ReadOnlySpan<byte> bytes = file.GetBuffer().AsSpan(0, (int)file.Length);
        return StrictUtf8.GetString(bytes.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? bytes[3..] : bytes);
    }

    private static string ReadWord(Stream file)
    {
        using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 512)
            throw new AttachmentTooLarge();
        XElement? types = ReadXml(archive, "[Content_Types].xml").Root;
        bool documentType = types?.Name == ContentTypes + "Types" && types.Elements(ContentTypes + "Override").Any(element =>
            (string?)element.Attribute("PartName") == "/word/document.xml" &&
            (string?)element.Attribute("ContentType") == "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml");
        if (!documentType)
            throw new InvalidDataException("Missing Word document content type.");
        XElement? root = ReadXml(archive, "word/document.xml").Root;
        XNamespace ns = root?.Name.Namespace ?? XNamespace.None;
        if ((ns != Word && ns != StrictWord) || root!.Name != ns + "document" || root.Element(ns + "body") is not { } body)
            throw new InvalidDataException("Invalid Word document body.");
        var output = new StringBuilder();
        foreach (var paragraph in body.Descendants(ns + "p").Where(element => !element.Ancestors(ns + "txbxContent").Any()))
        {
            foreach (var node in paragraph.Descendants().Where(element =>
                !element.Ancestors().TakeWhile(parent => parent != paragraph)
                    .Any(parent => parent.Name == ns + "del" || parent.Name == ns + "moveFrom" || parent.Name == ns + "txbxContent")))
            {
                if (node.Name == ns + "t")
                    output.Append(node.Value);
                else if (node.Name == ns + "tab" || node.Name == ns + "br" || node.Name == ns + "cr")
                    output.Append(' ');
                if (output.Length > TextLimit)
                    throw new AttachmentTooLarge();
            }
            output.Append('\n');
            if (output.Length > TextLimit)
                throw new AttachmentTooLarge();
        }
        return output.ToString();
    }

    private static XDocument ReadXml(ZipArchive archive, string name)
    {
        ZipArchiveEntry[] matches = archive.Entries.Where(entry => entry.FullName == name).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException("Missing or duplicated Word document part.");
        if (matches[0].Length > XmlLimit)
            throw new AttachmentTooLarge();
        using var body = matches[0].Open();
        using var xml = XmlReader.Create(body, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = XmlLimit,
        });
        return XDocument.Load(xml, LoadOptions.PreserveWhitespace);
    }

    private sealed class AttachmentTooLarge : Exception;
}
