using System.Text.Json;
using TypeOn.Inference;
using TypeOn.Preferences;

internal sealed class PersonalVoice(string data, Func<string, bool> entitled)
{
    private readonly object gate = new();
    private readonly string directory = Path.Combine(data, "personal-voice");

    public void Map(WebApplication app, Func<HttpContext, string?, IResult?> authorize, Action<string, Guid> invalidate)
    {
        const string route = "/v1/voice/{account}";
        app.MapGet(route, (HttpContext http, string account) => Use(http, account, requireEntitlement: false,
            () =>
            {
                var saved = Read(account);
                bool enabled = entitled(account);
                return !enabled && saved is null ? Results.StatusCode(StatusCodes.Status403Forbidden) :
                    Results.Ok(new VoiceAccess(account, saved, enabled));
            }));
        app.MapPut(route, async (HttpContext http, string account) =>
        {
            if (authorize(http, account) is { } denied) return denied;
            var update = await InferenceEndpoints.Read<VoiceUpdate>(http, 4096);
            if (update?.Message?.IsValid() != true || update.Document?.IsValid() != true)
                return Results.BadRequest();
            Guid? changed = null;
            var result = Use(http, account, requireEntitlement: true, () =>
            {
                var before = Read(account);
                if (before?.Revision != update.ExpectedRevision) return Results.Conflict();
                var profile = new VoiceProfile(Guid.NewGuid(), update.Message, update.Document);
                PreferenceFiles.Save(PathFor(account), profile);
                changed = before?.Revision;
                return Results.Ok(new VoiceAccess(account, profile));
            });
            if (changed is { } old) invalidate(account, old);
            return result;
        });
        app.MapDelete(route + "/{revision:guid}", (HttpContext http, string account, Guid revision) =>
        {
            if (revision == Guid.Empty) return Results.BadRequest();
            bool removed = false;
            var result = Use(http, account, requireEntitlement: false, () =>
            {
                var before = Read(account);
                if (before is null) return Results.NoContent();
                if (before.Revision != revision) return Results.Conflict();
                File.Delete(PathFor(account));
                removed = true;
                return Results.NoContent();
            });
            if (removed) invalidate(account, revision);
            return result;
        });

        IResult Use(HttpContext http, string account, bool requireEntitlement, Func<IResult> act)
        {
            if (authorize(http, account) is { } denied) return denied;
            lock (gate)
            {
                if (requireEntitlement && !entitled(account))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                try { return act(); }
                catch (Exception error) when (IsStorageError(error))
                { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
            }
        }
    }

    public (InferenceOutcome? Denied, InferenceRequest Request) Resolve(string account, InferenceRequest request)
    {
        if (request.Voice is not { } selection) return (null, request);
        lock (gate)
        {
            if (!entitled(account)) return (new(403, "voice_not_allowed"), request);
            if (!request.Locale.Equals("en", StringComparison.OrdinalIgnoreCase) &&
                !request.Locale.StartsWith("en-", StringComparison.OrdinalIgnoreCase))
                return (new(400, "voice_language"), request);
            try
            {
                var profile = Read(account);
                if (profile?.Revision != selection.Revision)
                    return (new(410, "voice_changed"), request);
                const string preserve = "Rewrite this paragraph without adding claims or changing its meaning, result, commitments, names, numbers, or links. ";
                return (null, request with { Instruction = preserve + profile.For(selection.Audience).Instruction(selection.Audience), Voice = null });
            }
            catch (Exception error) when (IsStorageError(error)) { return (new(503, "voice_unavailable"), request); }
        }
    }

    private VoiceProfile? Read(string account)
    {
        var profile = PreferenceFiles.Read<VoiceProfile>(PathFor(account));
        if (profile is { } saved && !saved.IsValid()) throw new InvalidDataException("Invalid voice profile.");
        return profile;
    }

    private string PathFor(string account) => Path.Combine(directory, account + ".json");

    private static bool IsStorageError(Exception error) => error is IOException or JsonException or
        UnauthorizedAccessException or InvalidDataException;
}
