using System.Globalization;
using System.Net;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed class WorkspaceRoutinesPanel
{
    private readonly WorkspaceConnectorClient client;
    private readonly PreferenceAccount account;
    private readonly string key;
    private readonly Func<bool> canUse;
    private readonly Func<Exception, bool> serviceError;
    private readonly CancellationToken lifetime;
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox time = new() { Header = "Daily time (24-hour HH:mm)", Text = "09:00", MaxLength = 5, Width = 180 };
    private readonly ComboBox zone = new() { Header = "Time zone", MinWidth = 200 };
    private readonly Button addTimer = new() { Content = "Start daily summary" };
    private readonly Button addEvent = new() { Content = "Watch queue approvals" };
    private readonly StackPanel routines = new() { Spacing = 10 };
    private readonly Button refresh = new() { Content = "Refresh routines" };
    private WorkspaceRoutineInfo[] snapshot = [];
    private ConnectorCatalog? catalog;
    private bool busy;

    public StackPanel Content { get; } = new() { Spacing = 9 };

    public WorkspaceRoutinesPanel(WorkspaceConnectorClient client, PreferenceAccount account, string key, Func<bool> canUse,
        Func<Exception, bool> serviceError, CancellationToken lifetime)
    {
        this.client = client;
        this.account = account;
        this.key = key;
        this.canUse = canUse;
        this.serviceError = serviceError;
        this.lifetime = lifetime;
        zone.ItemsSource = TimeZoneInfo.GetSystemTimeZones().Select(item => item.Id).Append("UTC")
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        zone.SelectedItem = TimeZoneInfo.Local.Id;
        if (zone.SelectedIndex == -1) zone.SelectedItem = "UTC";
        Content.Children.Add(new TextBlock { Text = "Daily summaries count the internal documents you can access.",
            TextWrapping = TextWrapping.Wrap });
        Content.Children.Add(Row(time, zone));
        Content.Children.Add(addTimer);
        Content.Children.Add(new TextBlock { Text = "Queue approvals log an item number after you approve an item.",
            TextWrapping = TextWrapping.Wrap });
        Content.Children.Add(addEvent);
        Content.Children.Add(refresh);
        Content.Children.Add(status);
        Content.Children.Add(routines);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        addTimer.Click += async (_, _) =>
        {
            if (!TimeOnly.TryParseExact(time.Text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var localTime))
            {
                status.Text = "Enter a time in HH:mm format.";
                return;
            }
            await Start(new(WorkspaceRoutineKind.DailyLibrarySummary, localTime, zone.SelectedItem as string));
        };
        addEvent.Click += async (_, _) => await Start(new(WorkspaceRoutineKind.QueueItemApproved, null, null));
        refresh.Click += async (_, _) => await Refresh();
        Render();
    }

    public void SetCatalog(ConnectorCatalog? value)
    {
        catalog = value;
        Render();
    }

    public Task Refresh() => Run(async () =>
    {
        catalog = await client.Read(account, key, lifetime);
        await Load();
    });

    private Task Start(CreateWorkspaceRoutine input) => Run(async () =>
    {
        await client.CreateRoutine(account, key, input, lifetime);
        await Load();
    });

    private Task Change(WorkspaceRoutineInfo routine, string command) => Run(async () =>
    {
        await client.ChangeRoutine(account, key, routine, command, lifetime);
        await Load();
    });

    private async Task Load()
    {
        snapshot = await client.Routines(account, key, lifetime);
        lifetime.ThrowIfCancellationRequested();
    }

    private async Task Run(Func<Task> operation)
    {
        if (busy || lifetime.IsCancellationRequested || !canUse()) return;
        busy = true;
        status.Text = "";
        Render();
        try { await operation(); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) when (serviceError(error))
        {
            if (lifetime.IsCancellationRequested) return;
            status.Text = error switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Conflict } => "The routine changed. Refresh and try again.",
                HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => "Connect the required scope and install the matching agent.",
                HttpRequestException { StatusCode: HttpStatusCode.BadRequest } => "Check the time and time zone.",
                _ => "Routine activity is unavailable. Try refreshing.",
            };
        }
        finally
        {
            busy = false;
            if (!lifetime.IsCancellationRequested) Render();
        }
    }

    private void Render()
    {
        bool enabled = !busy && canUse();
        refresh.IsEnabled = enabled;
        bool canTimer = CatalogAllows(ConnectorScope.ReadEvidence, AgentDefinition.BuiltInId);
        bool canEvent = CatalogAllows(ConnectorScope.CreateReviewItem, AgentDefinition.QueueAgentId);
        addTimer.IsEnabled = enabled && canTimer && CanStart(WorkspaceRoutineKind.DailyLibrarySummary);
        addEvent.IsEnabled = enabled && canEvent && CanStart(WorkspaceRoutineKind.QueueItemApproved);
        time.IsEnabled = zone.IsEnabled = addTimer.IsEnabled;
        routines.Children.Clear();
        if (snapshot.Length == 0) routines.Children.Add(new TextBlock { Text = "No routines yet." });
        foreach (var routine in snapshot)
        {
            bool timer = routine.Kind == WorkspaceRoutineKind.DailyLibrarySummary;
            string name = timer ? "Daily library summary" : "Queue approval activity";
            string schedule = timer ? $" · {routine.LocalTime?.ToString("HH:mm", CultureInfo.InvariantCulture)} · {routine.TimeZone}" : "";
            routines.Children.Add(new TextBlock { Text = $"{name} · {routine.Status}{schedule}", TextWrapping = TextWrapping.Wrap });
            string next = routine.NextDue is { } due ? $" · Next {due.UtcDateTime:yyyy-MM-dd HH:mm} UTC" : "";
            string pending = routine.PendingKey is not null ? " · 1 pending" : "";
            routines.Children.Add(new TextBlock { Text = $"{routine.CompletedCount} completed{pending}{next}", TextWrapping = TextWrapping.Wrap });
            foreach (var run in routine.RecentRuns.Take(3))
            {
                string result = run.DocumentCount is { } documents ? $"{documents} accessible documents" : $"Queue item {run.QueueItemNumber}";
                routines.Children.Add(new TextBlock { Text = $"{run.TriggeredAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC · {result}" });
            }
            if (routine.Status == WorkspaceRoutineStatus.Revoked) continue;
            bool active = routine.Status == WorkspaceRoutineStatus.Active;
            string verb = active ? "Pause" : "Resume";
            var toggle = new Button { Content = verb, IsEnabled = enabled && (active || (timer ? canTimer : canEvent)) };
            var revoke = new Button { Content = "Revoke", IsEnabled = enabled };
            AutomationProperties.SetName(toggle, $"{verb} {name}");
            AutomationProperties.SetName(revoke, $"Revoke {name}");
            toggle.Click += async (_, _) => await Change(routine, active ? "pause" : "resume");
            revoke.Click += async (_, _) => await Change(routine, "revoke");
            routines.Children.Add(Row(toggle, revoke));
        }
    }

    private bool CatalogAllows(ConnectorScope scope, string agent) => catalog is { } value &&
        (value.ConnectedScopes & scope) == scope && value.Installed.Contains(new(agent, 1));

    private bool CanStart(WorkspaceRoutineKind kind) =>
        !snapshot.Any(routine => routine.Kind == kind && routine.Status != WorkspaceRoutineStatus.Revoked);

    private static StackPanel Row(params UIElement[] controls)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }
}
