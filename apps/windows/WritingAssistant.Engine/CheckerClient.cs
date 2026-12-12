using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using TypeOn.Guides;
using TypeOn.Preferences;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]

namespace WritingAssistant.Engine;

public sealed class CheckerClient : IDisposable
{
    public const uint SupportedAbiVersion = 1;
    public const uint SupportedSchemaVersion = 1;

    private readonly CheckerHandle handle;
    private readonly object gate = new();

    public static uint AbiVersion => NativeMethods.GetAbiVersion();

    public CheckerClient()
    {
        uint version = AbiVersion;
        if (version != SupportedAbiVersion)
            throw new NotSupportedException($"Checker ABI {version} is unsupported.");

        int status = NativeMethods.Create(out handle);
        if (status != 0 || handle.IsInvalid)
        {
            handle.Dispose();
            throw new InvalidOperationException($"The checker could not be created (status {status}).");
        }
    }

    public unsafe AnalysisResult Analyze(AnalysisRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SchemaVersion != SupportedSchemaVersion)
            throw new NotSupportedException($"Request schema {request.SchemaVersion} is unsupported.");

        byte[] input = JsonSerializer.SerializeToUtf8Bytes(request, JsonSerializerOptions.Web);
        byte[] reply;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(handle.IsClosed, this);
            fixed (byte* data = input)
            {
                int status = NativeMethods.Analyze(handle, data, (nuint)input.Length, out NativeBytes output);
                try
                {
                    if (status != 0)
                        throw new InvalidOperationException($"The checker rejected the request (status {status}).");
                    if (output.Data == 0 || output.Length == 0 || output.Length > int.MaxValue)
                        throw new InvalidDataException("The checker returned an invalid response buffer.");

                    reply = new byte[(int)output.Length];
                    Marshal.Copy(output.Data, reply, 0, reply.Length);
                }
                finally
                {
                    NativeMethods.FreeBytes(output);
                }
            }
        }

        return AnalysisResult.Read(request, reply);
    }

    public void Dispose()
    {
        lock (gate)
            handle.Dispose();
    }
}

public sealed record AnalysisRequest(uint SchemaVersion, string EditorId, string ParagraphId, ulong Revision,
    string Locale, string Text, ulong PreferencesVersion, WritingOptions? Preferences = null, string? LanguageMode = null,
    OrganizationGuide? OrganizationGuide = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SelectionToneOnly { get; init; }
}

public sealed record AnalysisResult(uint SchemaVersion, string EditorId, string ParagraphId, ulong Revision,
    ulong PreferencesVersion, Suggestion[] Suggestions, ToneFinding[]? Tones = null, ImpactNote? Impact = null,
    string? Language = null, GuideFinding? Guide = null)
{
    internal bool Matches(AnalysisRequest request) => SchemaVersion == request.SchemaVersion &&
        EditorId == request.EditorId && ParagraphId == request.ParagraphId &&
        Revision == request.Revision && PreferencesVersion == request.PreferencesVersion;

    internal static AnalysisResult Read(AnalysisRequest request, ReadOnlySpan<byte> reply)
    {
        AnalysisResult? result = JsonSerializer.Deserialize<AnalysisResult>(reply, JsonSerializerOptions.Web);
        if (result is null || !result.Matches(request) || result.Suggestions is null)
        {
            throw new InvalidDataException("The checker response does not identify the requested snapshot.");
        }
        if (request.OrganizationGuide is { } guide
            ? result.Guide is not { } reported || reported.Organization != guide.Organization ||
                reported.Group != guide.Group || reported.Version != guide.Version
            : result.Guide is not null)
            throw new InvalidDataException("The checker response does not identify the requested style guide.");

        if (result.Tones?.Any(tone => tone is null || string.IsNullOrWhiteSpace(tone.Label) || tone.Explanation is null) == true ||
            result.Impact is { } note && (note.Title is null || note.Explanation is null) ||
            result.Guide?.BrandTone is { } brand && (brand.Profile is null || brand.Outcome is null ||
                brand.Preferred is null || brand.Discouraged is null))
            throw new InvalidDataException("The checker returned incomplete writing feedback.");

        // The Rust serializer emits disjoint edits in document order. Dismissal
        // keys and bulk edits would be ambiguous if either invariant were lost.
        var occurrences = result.Suggestions.Length > 1 ? new HashSet<string>(StringComparer.Ordinal) : null;
        int end = 0;
        foreach (Suggestion suggestion in result.Suggestions)
        {
            if (suggestion is null || suggestion.Start < end ||
                string.IsNullOrWhiteSpace(suggestion.OccurrenceId) || occurrences?.Add(suggestion.OccurrenceId) == false ||
                string.IsNullOrWhiteSpace(suggestion.Category) || string.IsNullOrWhiteSpace(suggestion.RuleId) ||
                string.IsNullOrWhiteSpace(suggestion.Source) || suggestion.Explanation is null ||
                suggestion.Source == "organization" && result.Guide is null ||
                suggestion.Replacements is not { Length: > 0 } ||
                suggestion.Replacements.Any(item => !ReviewText.IsValid(item)) ||
                !ReviewText.Matches(request.Text, suggestion))
            {
                throw new InvalidDataException("The checker returned an invalid or ambiguous suggestion.");
            }
            end = suggestion.End;
        }

        return result;
    }
}

public sealed record Suggestion(string OccurrenceId, string RuleId, string Category, string Source,
    int Start, int End, string Original, string[] Replacements, string Explanation);

public sealed record ToneFinding(string Label, string Explanation);

public sealed record GuideFinding(string Organization, string Group, long Version, BrandToneFinding? BrandTone);

public sealed record BrandToneFinding(string Profile, string Outcome, string[] Preferred, string[] Discouraged)
{
    public string Describe() => Outcome switch
    {
        "discouraged" => $"{string.Join(", ", Discouraged)} signals are discouraged for this audience.",
        "aligned" => $"{string.Join(", ", Preferred)} signals match this audience’s preferred tone.",
        _ => "There is no clear match to this audience’s preferred or discouraged tones.",
    };
}

public sealed record ImpactNote(string Title, string Explanation);

[StructLayout(LayoutKind.Sequential)]
internal struct NativeBytes
{
    internal nint Data;
    internal nuint Length;
}

internal sealed class CheckerHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
{
    protected override bool ReleaseHandle()
    {
        NativeMethods.Destroy(handle);
        return true;
    }
}

internal static partial class NativeMethods
{
    private const string Library = "writing_engine.dll";

    [LibraryImport(Library, EntryPoint = "checker_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint GetAbiVersion();

    [LibraryImport(Library, EntryPoint = "checker_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int Create(out CheckerHandle handle);

    [LibraryImport(Library, EntryPoint = "checker_analyze")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static unsafe partial int Analyze(CheckerHandle handle, byte* data, nuint length, out NativeBytes output);

    [LibraryImport(Library, EntryPoint = "checker_bytes_free")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FreeBytes(NativeBytes buffer);

    [LibraryImport(Library, EntryPoint = "checker_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void Destroy(nint handle);
}
