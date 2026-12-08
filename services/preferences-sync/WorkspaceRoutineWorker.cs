using System.Text.Json;

internal sealed class WorkspaceRoutineWorker(ILogger<WorkspaceRoutineWorker> logger) : BackgroundService
{
    private Action<CancellationToken>? sweep;

    public void Configure(Action<CancellationToken> process) => sweep = process;

    public void Sweep(CancellationToken token = default) => sweep?.Invoke(token);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (sweep is null) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            Sweep(stoppingToken);
    }

    public void ProcessAccount(Action process)
    {
        try { process(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(error, "Could not read or persist workspace routine state. The worker will retry.");
        }
    }
}
