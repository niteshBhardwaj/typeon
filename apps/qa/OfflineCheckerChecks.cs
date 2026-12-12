namespace WritingAssistant.Engine
{
    // The queue's default constructor references the native client. Fail
    // immediately if a check ever uses it instead of the injected delegate.
    internal sealed class CheckerClient : IDisposable
    {
        public AnalysisResult Analyze(AnalysisRequest request) => throw new Exception("Unexpected native analysis");
        public void Dispose() { }
    }

    public static class OfflineCheckerChecks
    {
        private sealed record Sample(AnalysisRequest Request, JsonElement Reply, string Expected);

        public static int Replay(byte[] json)
        {
            var cases = JsonSerializer.Deserialize<Sample[]>(json, JsonSerializerOptions.Web)!;
            foreach (var sample in cases)
            {
                var input = sample.Request;
                var bytes = Encoding.UTF8.GetBytes(sample.Reply.GetRawText());
                var result = AnalysisResult.Read(input, bytes);
                var edits = result.Suggestions.Reverse().ToArray();
                var draft = new DraftReview().Apply(input.Text, edits);
                var plan = DocumentReview.PlanReplacement(input.Text, edits);
                var document = plan is { } p ? input.Text[..p.Start] + p.Text + input.Text[p.End..] : null;
                if ((draft ?? input.Text) != sample.Expected || (document ?? input.Text) != sample.Expected ||
                    (edits.Length == 0) != (draft is null && plan is null))
                    throw new InvalidOperationException("Edit mismatch in " + input.ParagraphId);
            }
            return cases.Length;
        }

        public static async Task<int> Run()
        {
            int checks = 0;
            var failures = new List<string>();
            void Require(bool ok, string name)
            {
                checks++;
                if (!ok) failures.Add(name);
            }
            var request = new AnalysisRequest(1, "local", "first", 9, "en-US", "😀 We was. We was.", 3);
            var a = new Suggestion("a", "agreement", "grammar", "local", 6, 9, "was", ["were"], "Agreement");
            var b = a with { OccurrenceId = "b", Start = 14, End = 17 };
            var reply = new AnalysisResult(1, "local", "first", 9, 3, [a, b]);
            var guide = new OrganizationGuide("team", "group", 2, new GuidePack([], null));
            var guided = request with { OrganizationGuide = guide };
            var report = new GuideFinding("team", "group", 2, null);
            bool Accepts(AnalysisResult? value, AnalysisRequest? input = null)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web);
                try { return AnalysisResult.Read(input ?? request, bytes).Suggestions.Length == value?.Suggestions.Length; }
                catch (Exception e) when (e is InvalidDataException or JsonException) { return false; }
            }
            Require(Accepts(reply), "valid reply");
            Require(Accepts(reply with { Suggestions = [] }), "clean reply");
            Require(Accepts(reply with { Suggestions = [a with { Replacements = [""] }] }), "deletion");
            Require(Accepts(reply with { Suggestions = [a with { Start = 0, End = 2, Original = "😀" }] }), "whole emoji");
            Require(!Accepts(null), "null reply");
            foreach (var invalid in new[] { reply with { SchemaVersion = 2 }, reply with { EditorId = "other" },
                reply with { ParagraphId = "" }, reply with { Revision = 10 }, reply with { PreferencesVersion = 4 },
                reply with { Suggestions = null! }, reply with { Suggestions = [null!] } })
                Require(!Accepts(invalid), "snapshot or missing findings");
            Require(Accepts(reply with { Guide = report }, guided), "matching guide");
            Require(!Accepts(reply, guided), "missing guide");
            Require(!Accepts(reply with { Guide = report with { Version = 1 } }, guided), "stale guide");
            Require(!Accepts(reply with { Guide = report }), "unexpected guide");
            Require(!Accepts(reply with { Tones = [null!] }), "null tone");
            Require(!Accepts(reply with { Guide = report with {
                BrandTone = new("team", "aligned", null!, []) } }, guided), "null brand labels");
            Require(!Accepts(reply with { Suggestions = [a, b with { OccurrenceId = "a" }] }), "duplicate occurrence");
            Require(!Accepts(reply with { Suggestions = [a, a with { OccurrenceId = "c" }] }), "overlap");
            Require(!Accepts(reply with { Suggestions = [b, a] }), "unsorted ranges");
            foreach (var invalid in new[] { a with { Category = null! }, a with { OccurrenceId = "" },
                a with { RuleId = null! }, a with { Source = "" }, a with { Source = "organization" }, a with { Start = -1 },
                a with { End = 99 }, a with { Original = "bad" }, a with { Replacements = [] },
                a with { Replacements = [null!] }, a with { Replacements = ["were", "bad\0"] } })
                Require(!Accepts(reply with { Suggestions = [invalid] }), "invalid " + invalid);

            var messages = Channel.CreateUnbounded<ParagraphCheck>();
            var limit = TimeSpan.FromSeconds(3);
            async Task<ParagraphCheck> Read() => await messages.Reader.ReadAsync().AsTask().WaitAsync(limit);
            AnalysisResult Local(AnalysisRequest snapshot) => reply with { Revision = snapshot.Revision };
            using var queue = new ParagraphCheckQueue(msg => messages.Writer.TryWrite(msg), Local, TimeSpan.Zero);
            queue.Schedule(request);
            var stale = await Read();
            queue.Invalidate();
            Require(!queue.TryPublish(stale, _ => { }), "late publish");
            foreach (var failure in new Exception[] { new IOException(), new TimeoutException(), new JsonException(),
                new HttpRequestException(), new OperationCanceledException() })
            {
                queue.Schedule(request, _ => Task.FromException<AnalysisResult>(failure));
                var item = await Read();
                Require(item.Result is null && queue.TryPublish(item, _ => { }), failure.GetType().Name);
            }
            queue.Schedule(request, _ => Task.FromResult(reply with { EditorId = "other" }));
            Require((await Read()).Result is null, "wrong editor");
            queue.Schedule(request with { Revision = 22 });
            var latest = await Read();
            Require(latest.Result?.Revision == 22 && queue.TryPublish(latest, _ => { }), "recovery");
            Require(!queue.TryPublish(latest, _ => { }), "double publication");

            // Start each lookup before invalidation. No sleeps or external services.
            for (int i = 0; i < 100; i++)
            {
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                queue.ScheduleWithGuide(request, async (snapshot, token) =>
                {
                    if (i == 1) token.Register(() => throw new IOException("Retired transport failed to cancel"));
                    entered.SetResult();
                    try { await Task.Delay(Timeout.Infinite, token); }
                    finally { cancelled.SetResult(); }
                    return Local(snapshot);
                });
                await entered.Task.WaitAsync(limit);
                if (i % 2 == 0) queue.Invalidate();
                var newer = request with { Revision = (ulong)(i + 30) };
                queue.Schedule(newer);
                await cancelled.Task.WaitAsync(limit);
                var next = await Read();
                Require(ReferenceEquals(newer, next.Request), "superseded guide");
                Require(queue.TryPublish(next, _ => { }) && !queue.IsPending(newer.Revision, 3), "publish after cancellation");
            }
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            queue.ScheduleWithGuide(request, async (snapshot, token) =>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { stopped.SetResult(); }
                return Local(snapshot);
            });
            await started.Task.WaitAsync(limit);
            queue.Dispose();
            await stopped.Task.WaitAsync(limit);
            queue.Schedule(request);
            Require(!queue.IsPending(request.Revision, 3) && !messages.Reader.TryRead(out _), "disposed worker");
            if (failures.Count != 0) throw new InvalidOperationException(string.Join(", ", failures));
            return checks;
        }
    }
}
