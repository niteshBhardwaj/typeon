using System.Security.Cryptography;
using System.Text;
using TypeOn.Preferences;

await SyncService.Build(args).RunAsync();

public static class SyncService
{
    public static WebApplication Build(string[] args, TimeProvider? clock = null) => Build(args, clock, runRoutines: true);

    internal static WebApplication Build(string[] args, TimeProvider? clock, bool runRoutines)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 8 * 1024 * 1024);
        builder.Services.AddSingleton<WorkspaceRoutineWorker>();
        if (runRoutines)
            builder.Services.AddHostedService(services => services.GetRequiredService<WorkspaceRoutineWorker>());
        var accounts = builder.Configuration.GetSection("AccountKeys").GetChildren().ToDictionary(
            entry => entry.Key, entry => Convert.FromHexString(entry.Value ?? ""), StringComparer.Ordinal);
        if (accounts.Count == 0 || accounts.Any(entry => !PreferenceAccount.ValidId(entry.Key) || entry.Value.Length != 32))
            throw new InvalidOperationException("Configure at least one account with a SHA-256 hash of its access key.");

        string data = Path.GetFullPath(builder.Configuration["DataDirectory"] ??
            throw new InvalidOperationException("Configure a private DataDirectory for account preferences."));
        var app = builder.Build();
        var gates = accounts.Keys.ToDictionary(id => id, _ => new object(), StringComparer.Ordinal);
        var workPolicies = new ManagedPolicies(builder.Configuration, accounts.Keys);

        IResult? Authorize(HttpContext http, string? account)
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!http.Request.IsHttps && !(http.Connection.RemoteIpAddress is { } address && System.Net.IPAddress.IsLoopback(address)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            string authorization = http.Request.Headers.Authorization.ToString();
            string key = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? authorization[7..] : "";
            if (account is null || !accounts.TryGetValue(account, out var hash) ||
                !PreferenceAccount.ValidAccessKey(key) ||
                !CryptographicOperations.FixedTimeEquals(hash, SHA256.HashData(Encoding.UTF8.GetBytes(key))))
                return Results.Unauthorized();
            return null;
        }

        app.MapPost("/v1/preferences", (HttpContext http, SyncRequest input) =>
        {
            if (Authorize(http, input.Account) is { } denied)
                return denied;
            lock (gates[input.Account])
            {
                try
                {
                    if (input.State is null)
                        return Results.BadRequest();
                    input.State.Validate();
                    string path = Path.Combine(data, input.Account + ".json");
                    var saved = PreferenceFiles.Read<PreferenceState>(path) ?? PreferenceState.Empty();
                    saved.Validate();
                    var merged = saved.Merge(input.State);
                    if (!ReferenceEquals(merged, saved))
                        PreferenceFiles.Save(path, merged);
                    return Results.Ok(new SyncResponse(input.Account, merged));
                }
                catch (InvalidDataException)
                {
                    return Results.BadRequest();
                }
            }
        });

        app.MapSnippetGroups(data, Authorize);
        app.MapStyleGuides(data, Authorize, clock ?? TimeProvider.System);
        app.MapKnowledge(data, Authorize, clock ?? TimeProvider.System);
        app.MapProgress(data, Authorize, clock ?? TimeProvider.System);
        app.MapSharedDrafts(data, Authorize, account => accounts.ContainsKey(account) && workPolicies.Get(account) is null,
            clock ?? TimeProvider.System);
        app.MapWorkspaceConnectors(data, Authorize, workPolicies, clock ?? TimeProvider.System);
        app.MapGet("/v1/managed-policy/{account}", (HttpContext http, string account) =>
            Authorize(http, account) ?? (workPolicies.Get(account) is { } policy ? Results.Ok(policy) : Results.NotFound()));
        app.MapInference(data, Authorize, clock ?? TimeProvider.System, workPolicies);
        return app;
    }
}
