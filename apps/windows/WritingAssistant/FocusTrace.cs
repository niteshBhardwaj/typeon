using System.Diagnostics;
using System.Threading.Channels;
using WritingAssistant.Badge;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

// Opt-in local diagnostics for synthetic fixtures. Never include field text or window titles.
internal sealed class FocusTrace : IDisposable
{
    private readonly Channel<string> lines = Channel.CreateBounded<string>(new BoundedChannelOptions(8192)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
    });
    private readonly Task writer;
    private long dropped;

    public FocusTrace(string path)
    {
        var file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        writer = Task.Run(async () =>
        {
            try
            {
                using (file)
                {
                    while (await lines.Reader.WaitToReadAsync().ConfigureAwait(false))
                    {
                        for (int count = 0; count < 256 && lines.Reader.TryRead(out string? line); count++)
                            await file.WriteLineAsync(line).ConfigureAwait(false);
                        long missed = Interlocked.Exchange(ref dropped, 0);
                        if (missed > 0)
                            await file.WriteLineAsync(FormattableString.Invariant(
                                $"{DateTimeOffset.Now:O}\t\tTraceDropped\t\t\t\t{missed}\tqpc={Stopwatch.GetTimestamp()}")).ConfigureAwait(false);
                        await file.FlushAsync().ConfigureAwait(false);
                    }
                }
            }
            catch (IOException)
            {
                lines.Writer.TryComplete();
            }
        });
    }

    public void Reading(long revision, FieldIdentity field) =>
        Write(revision, "ReadAttempt", field.Window, field.RuntimeId);

    public void Observe(FocusObservation observation) => Write(observation.Revision, observation.State.ToString(),
        observation.Window, observation.Paragraph?.Field.RuntimeId,
        observation.Paragraph switch
        {
            { NotepadCaret: int caret } paragraph => $"\tRichEditD2DPT\t{paragraph.NativeWindow}\t{caret}",
            { OutlookSurface: { } surface } => $"\t{surface}",
            _ when observation.FieldDiagnostic is { } diagnostic => $"\t{diagnostic}",
            _ => "",
        });

    public void Review(string kind, FocusedParagraph paragraph, long timestamp = 0) =>
        Write(paragraph.Revision, kind, paragraph.Field.Window, paragraph.Field.RuntimeId, timestamp: timestamp);

    public void Selection(string kind, WritingSelectionAnchor anchor) =>
        Write(anchor.Revision, kind, anchor.Field.Window, anchor.Field.RuntimeId);

    public void Policy(string kind, string? detail = null) =>
        Write(null, kind, null, null, detail is null ? "" : $"\t{detail}");

    public void Badge(BadgeEvent change) => Write(null, change.Kind, change.Target.Field.Window, change.Target.Field.RuntimeId,
        $"\t{change.Corner}\t{change.Bounds.X},{change.Bounds.Y},{change.Bounds.Width},{change.Bounds.Height}" +
        $"\t{change.Target.Bounds.X},{change.Target.Bounds.Y},{change.Target.Bounds.Width},{change.Target.Bounds.Height}");

    public void Underline(UnderlineEvent change) => Write(change.Revision, change.Kind, change.Field.Window, change.Field.RuntimeId,
        $"\t{string.Join(';', change.Segments.Select(rect => $"{rect.X},{rect.Y},{rect.Width},{rect.Height}"))}");

    public void PointerReview(string kind, UnderlineClick hit, long timestamp = 0) =>
        Write(hit.Revision, kind, hit.Field.Window, hit.Field.RuntimeId, $"\t{hit.Span.Start},{hit.Span.End}", timestamp);

    public void Analysis(ParagraphCheck check)
    {
        AnalysisResult? result = check.Result;
        Write((long)check.Request.Revision, "EngineStarted", null, check.Request.ParagraphId, timestamp: check.EngineStarted);
        Write((long)check.Request.Revision, "EngineFinished", null, check.Request.ParagraphId, timestamp: check.EngineFinished);
        string details = result is null ? "" :
            $"\t{result.Suggestions.Length}\t{string.Join(';', result.Suggestions.Select(item => $"{item.Start},{item.End}"))}";
        Write((long)check.Request.Revision, result is null ? "AnalysisUnavailable" : "AnalysisPublished", null,
            check.Request.ParagraphId, details);
        if (result?.Tones is { Length: > 0 } tones)
            Write((long)check.Request.Revision, "TonePublished", null, check.Request.ParagraphId, $"\t{tones.Length}");
        if (result?.Impact is not null)
            Write((long)check.Request.Revision, "ImpactPublished", null, check.Request.ParagraphId);
    }

    private void Write(long? revision, string state, HostWindow? window, string? field, string details = "", long timestamp = 0)
    {
        if (timestamp == 0)
            timestamp = Stopwatch.GetTimestamp();
        if (!lines.Writer.TryWrite(FormattableString.Invariant(
            $"{DateTimeOffset.Now:O}\t{revision}\t{state}\t{window?.ProcessId}\t{window?.Handle}\t{field}{details}\tqpc={timestamp}")))
            Interlocked.Increment(ref dropped);
    }

    public void Dispose()
    {
        lines.Writer.TryComplete();
        writer.Wait(TimeSpan.FromMilliseconds(250));
    }
}
