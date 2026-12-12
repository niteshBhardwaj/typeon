using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace WritingAssistant.Engine;

public sealed record ParagraphCheck(AnalysisRequest Request, AnalysisResult? Result,
    long EngineStarted = 0, long EngineFinished = 0);

public sealed class ParagraphCheckQueue : IDisposable
{
    private readonly Channel<Work> pending = Channel.CreateBounded<Work>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
    });
    private readonly object gate = new();
    private readonly Action<ParagraphCheck> ready;
    private readonly Func<AnalysisRequest, AnalysisResult> analyze;
    private readonly TimeSpan debounce;
    private Work? current;
    private ParagraphCheck? completed;
    private bool disposed;

    public ParagraphCheckQueue(Action<ParagraphCheck> ready)
        : this(ready, AnalyzeLocally, TimeSpan.FromMilliseconds(100))
    {
    }

    internal ParagraphCheckQueue(Action<ParagraphCheck> ready, Func<AnalysisRequest, AnalysisResult> analyze,
        TimeSpan debounce)
    {
        this.ready = ready;
        this.analyze = analyze;
        this.debounce = debounce;
        _ = Task.Run(RunAsync);
    }

    public void Schedule(AnalysisRequest request, Func<AnalysisRequest, Task<AnalysisResult>>? analyzeWithGuide = null)
    {
        lock (gate)
        {
            if (disposed)
                return;

            current = new Work(request, Stopwatch.GetTimestamp(), analyzeWithGuide);
            completed = null;
            pending.Writer.TryWrite(current);
        }
    }

    public void Invalidate()
    {
        lock (gate)
            ClearPending();
    }

    public bool IsPending(ulong revision, ulong preferencesVersion)
    {
        lock (gate)
            return current?.Request is { } request && request.Revision == revision &&
                request.PreferencesVersion == preferencesVersion;
    }

    // A posted completion can reach the UI after the active snapshot has changed.
    public bool TryPublish(ParagraphCheck check, Action<ParagraphCheck> publish)
    {
        lock (gate)
        {
            if (!ReferenceEquals(check, completed))
                return false;

            completed = null;
            current = null;
            publish(check);
            return true;
        }
    }

    private async Task RunAsync()
    {
        await foreach (Work work in pending.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            TimeSpan delay = debounce - Stopwatch.GetElapsedTime(work.QueuedAt);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay).ConfigureAwait(false);

            if (!IsCurrent(work))
                continue;

            AnalysisResult? result;
            long started = Stopwatch.GetTimestamp();
            try
            {
                result = work.AnalyzeWithGuide is { } withGuide
                    ? await withGuide(work.Request).ConfigureAwait(false) : analyze(work.Request);
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or
                DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException or JsonException or
                OperationCanceledException or HttpRequestException or IOException or TimeoutException)
            {
                result = null;
            }

            if (result is not null && !result.Matches(work.Request))
                result = null;

            var check = new ParagraphCheck(work.Request, result, started, Stopwatch.GetTimestamp());
            lock (gate)
            {
                if (!ReferenceEquals(work, current))
                    continue;
                completed = check;
            }
            ready(check);
        }
    }

    private bool IsCurrent(Work work)
    {
        lock (gate)
            return ReferenceEquals(work, current);
    }

    private static AnalysisResult AnalyzeLocally(AnalysisRequest request)
    {
        using var checker = new CheckerClient();
        return checker.Analyze(request);
    }

    private void ClearPending()
    {
        current = null;
        completed = null;
        pending.Reader.TryRead(out _);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            ClearPending();
            pending.Writer.TryComplete();
        }
    }

    private sealed record Work(AnalysisRequest Request, long QueuedAt, Func<AnalysisRequest, Task<AnalysisResult>>? AnalyzeWithGuide);
}
