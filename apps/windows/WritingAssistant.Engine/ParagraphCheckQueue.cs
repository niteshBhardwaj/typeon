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
    private long? invalidatedAt;
    private ParagraphCheck? completed;
    private CancellationTokenSource? runningGuide;
    private Task guideCancellation = Task.CompletedTask;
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

    public void Schedule(AnalysisRequest request, Func<AnalysisRequest, Task<AnalysisResult>>? analyzeWithGuide = null) =>
        Enqueue(request, analyzeWithGuide is null ? null : (snapshot, _) => analyzeWithGuide(snapshot));

    public void ScheduleWithGuide(AnalysisRequest request,
        Func<AnalysisRequest, CancellationToken, Task<AnalysisResult>> analyzeWithGuide) =>
        Enqueue(request, analyzeWithGuide);

    private void Enqueue(AnalysisRequest request,
        Func<AnalysisRequest, CancellationToken, Task<AnalysisResult>>? analyzeWithGuide)
    {
        lock (gate)
        {
            if (disposed)
                return;

            CancelGuide();
            // Count time already spent waiting for the host to settle toward
            // the debounce period for this revision. Never delay an edit twice.
            current = new Work(request, invalidatedAt ?? Stopwatch.GetTimestamp(), analyzeWithGuide);
            invalidatedAt = null;
            completed = null;
            pending.Writer.TryWrite(current);
        }
    }

    public void Invalidate()
    {
        lock (gate)
        {
            invalidatedAt = Stopwatch.GetTimestamp();
            ClearPending();
        }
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

            CancellationTokenSource? guide = null;
            lock (gate)
            {
                if (!ReferenceEquals(work, current))
                    continue;
                if (work.AnalyzeWithGuide is not null)
                    runningGuide = guide = new();
            }

            AnalysisResult? result;
            long started = Stopwatch.GetTimestamp();
            try
            {
                result = work.AnalyzeWithGuide is { } withGuide
                    ? await withGuide(work.Request, guide!.Token).ConfigureAwait(false) : analyze(work.Request);
            }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or
                DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or NotSupportedException or JsonException or
                OperationCanceledException or HttpRequestException or IOException or TimeoutException)
            {
                result = null;
            }
            finally
            {
                if (guide is not null)
                {
                    Task cancellation;
                    lock (gate)
                    {
                        runningGuide = null;
                        cancellation = guideCancellation;
                        guideCancellation = Task.CompletedTask;
                    }
                    try { await cancellation.ConfigureAwait(false); }
                    catch (AggregateException)
                    {
                        // CancelAsync aggregates failures from registered callbacks.
                        // The retired lookup cannot publish or stop the next check.
                    }
                    finally { guide.Dispose(); }
                }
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

    // Called under gate. Never invoke a guide's cancellation callbacks on the
    // focus thread or dispose its source while those callbacks are running.
    private void CancelGuide()
    {
        if (runningGuide is not null)
        {
            guideCancellation = runningGuide.CancelAsync();
            runningGuide = null;
        }
    }

    private static AnalysisResult AnalyzeLocally(AnalysisRequest request)
    {
        using var checker = new CheckerClient();
        return checker.Analyze(request);
    }

    private void ClearPending()
    {
        CancelGuide();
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

    private sealed record Work(AnalysisRequest Request, long QueuedAt,
        Func<AnalysisRequest, CancellationToken, Task<AnalysisResult>>? AnalyzeWithGuide);
}
