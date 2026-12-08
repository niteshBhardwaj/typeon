using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using TypeOn.Inference;
using TypeOn.Preferences;
using WritingAssistant.Engine;

if (args.Length != 3 || !Uri.TryCreate(args[0], UriKind.Absolute, out var endpoint) ||
    endpoint.Scheme != "http" || endpoint.Host != "127.0.0.1")
    throw new ArgumentException("Supply a loopback TypeOn service URL, an output directory, and a fixture file.");

var output = Directory.CreateDirectory(args[1]);
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
var fixture = JsonSerializer.Deserialize<Fixture>(await File.ReadAllTextAsync(args[2]), options)!;
var account = PreferenceAccount.Create(endpoint.ToString(), "qa31-local-writer");
var denied = PreferenceAccount.Create(endpoint.ToString(), "qa31-local-basic");
string key = account.Id.PadRight(43, 'q');
string deniedKey = denied.Id.PadRight(43, 'q');
var profiles = new VoiceClient();
var engine = new ParagraphRewrite(new InferenceClient());
using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(10));
var token = lifetime.Token;

var message = VoiceEnrollment.Analyze(fixture.MessageSample, authorized: true);
var document = VoiceEnrollment.Analyze(fixture.DocumentSample, authorized: true);
Check(message is { Register: "conversational", SentenceLength: "short", Contractions: true } &&
    document is { Register: "formal", SentenceLength: "balanced", Contractions: false }, "Unexpected enrollment traits.");
VoiceProfile initial = (await profiles.Save(account, key, new(null, message, document), token))?.Profile ??
    throw new InvalidOperationException("Could not enroll the disposable test account.");
VoiceProfile active = initial;
var packet = new List<object>();
var reveal = new List<object>();
try
{
    active = (await profiles.Save(account, key, new(initial.Revision, message, document with { SentenceLength = "varied" }), token))?.Profile ??
        throw new InvalidOperationException("Could not update the document traits.");
    Check(active.Revision != initial.Revision &&
        await profiles.Read(account, key, token) is { Profile: var persisted } && persisted == active,
        "The profile edit did not persist.");
    Check(await profiles.Save(denied, deniedKey, new(null, message, document), token) is null,
        "An account without voice entitlement saved a profile.");
    var first = fixture.Pairs[0].Original;
    Check((await Rewrite(first, VoiceAudience.Message, initial.Revision, account, key, 1, token)).Failure == "voice_changed",
        "The edited profile did not reject its old revision.");
    Check((await Rewrite(first, VoiceAudience.Message, active.Revision, denied, deniedKey, 1, token)).Failure == "voice_not_allowed",
        "An account without voice entitlement dispatched a voice request.");

    for (int index = 0; index < fixture.Pairs.Length; index++)
    {
        var item = fixture.Pairs[index];
        var firstAudience = RandomNumberGenerator.GetInt32(2) == 0 ? VoiceAudience.Message : VoiceAudience.Document;
        var secondAudience = firstAudience == VoiceAudience.Message ? VoiceAudience.Document : VoiceAudience.Message;
        var a = await Candidate(firstAudience);
        var b = await Candidate(secondAudience);
        packet.Add(new { item.Id, item.Kind, item.Original, item.Facts, Candidates = new[] { a, b } });
        reveal.Add(new { item.Id, A = firstAudience.ToString(), B = secondAudience.ToString() });
        Console.WriteLine($"Collected two candidates for {item.Id}.");

        async Task<object> Candidate(VoiceAudience audience)
        {
            string label = audience == firstAudience ? "A" : "B";
            var watch = Stopwatch.StartNew();
            var result = await Rewrite(item.Original, audience, active.Revision, account, key, (ulong)(index + 2), token);
            return new { Id = label, Text = result.Alternatives.FirstOrDefault(), result.Failure,
                AcceptedAlternatives = result.Alternatives.Length, ElapsedMs = Math.Round(watch.Elapsed.TotalMilliseconds) };
        }
    }
}
finally
{
    await profiles.Delete(account, key, active.Revision, CancellationToken.None);
}

var removed = await profiles.Read(account, key, token);
Check(removed is { Enabled: true, Profile: null }, "The deleted profile is still present.");
var afterDelete = await Rewrite(fixture.Pairs[0].Original, VoiceAudience.Message, active.Revision, account, key, 30, token);
Check(afterDelete.Failure == "voice_changed", "The deleted profile was accepted for a rewrite.");
await Save("blind-pairs.json", packet);
await Save("reveal.json", reveal);
await Save("account-checks.json", new { Enrollment = true, ProfileEdit = true, OldRevisionRejected = true,
    DeniedSave = true, DeniedRewrite = true, Deleted = true, DeletedRevisionRejected = true,
    MessageTraits = message, DocumentTraits = active.Document, Drafts = packet.Count });

Task<ParagraphRewriteResult> Rewrite(string passage, VoiceAudience audience, Guid profile, PreferenceAccount target,
    string accessKey, ulong revision, CancellationToken cancellation) => engine.Preview(target, accessKey, passage,
    revision, "en-US", audience == VoiceAudience.Message ? RewriteStyle.PersonalMessage : RewriteStyle.PersonalDocument,
    null, cancellation, new(profile, audience));

Task Save(string name, object value) => File.WriteAllTextAsync(Path.Combine(output.FullName, name),
    JsonSerializer.Serialize(value, options) + "\n", token);

static void Check(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed record Fixture(string MessageSample, string DocumentSample, VoiceCase[] Pairs);
sealed record VoiceCase(string Id, string Kind, string Original, string[] Facts);
