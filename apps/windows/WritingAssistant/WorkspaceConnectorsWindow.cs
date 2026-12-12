using System.Net;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using TypeOn.Preferences;
using Windows.Graphics;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed class WorkspaceConnectorsWindow : LauncherToolWindow
{
    private const ConnectorScope Read = ConnectorScope.ReadEvidence;
    private const ConnectorScope Write = ConnectorScope.CreateReviewItem;
    private readonly WorkspaceConnectorClient client = new();
    private readonly PreferenceAccount account;
    private readonly string key;
    private readonly Func<bool> canUse;
    private readonly Func<string, bool> isProtected;
    private readonly Func<Exception, bool> serviceError;
    private readonly CancellationTokenSource lifetime = new();
    private readonly StackPanel page = WorkspaceLayout.ToolPage();
    private readonly TextBlock status = Message();
    private readonly TextBlock connection = Message();
    private readonly CheckBox readScope = new() { Content = "Read internal evidence", IsChecked = true };
    private readonly CheckBox writeScope = new() { Content = "Create review queue items" };
    private readonly Button connect = new() { Content = "Connect" };
    private readonly Button disconnect = new() { Content = "Disconnect" };
    private readonly ComboBox agents = new() { Header = "Agent", MinWidth = 200 };
    private readonly TextBlock instructions = Message();
    private readonly Button install = new() { Content = "Install agent" };
    private readonly Button uninstall = new() { Content = "Remove agent" };
    private readonly TextBox claim = Input("Passage to check", 600, multiline: true);
    private readonly Button check = new() { Content = "Check passage" };
    private readonly TextBlock verdict = Message();
    private readonly StackPanel citations = new() { Spacing = 8 };
    private readonly TextBox title = Input("Item title", 120);
    private readonly TextBox body = Input("Item text", 4000, multiline: true);
    private readonly Button preview = new() { Content = "Preview queue item" };
    private readonly TextBlock previewText = Message();
    private readonly Button approve = new() { Content = "Approve queue item" };
    private readonly Button cancel = new() { Content = "Cancel preview" };
    private readonly StackPanel publisher = new() { Spacing = 8 };
    private readonly TextBox agentId = Input("Agent ID", 64);
    private readonly TextBox agentName = Input("Agent name", 72);
    private readonly TextBox agentInstructions = Input("Instructions shown to writers", 1600, multiline: true);
    private readonly CheckBox agentRead = new() { Content = "Read internal evidence", IsChecked = true };
    private readonly CheckBox agentWrite = new() { Content = "Create review queue items" };
    private readonly Button publish = new() { Content = "Publish version" };
    private readonly Button revoke = new() { Content = "Revoke selected version" };
    private readonly DispatcherQueueTimer evidenceLease;
    private ConnectorCatalog? catalog;
    private AgentVersionInput? editBase;
    private QueuePreview? queued;
    private string? scopedClaim;
    private bool closed;
    private bool busy;

    public WorkspaceConnectorsWindow(PreferenceAccount account, string key, Func<bool> canUse,
        Func<string, bool> isProtected, Func<Exception, bool> serviceError)
    {
        this.account = account;
        this.key = key;
        this.canUse = canUse;
        this.isProtected = isProtected;
        this.serviceError = serviceError;
        Title = "TypeOn Connected Agents";
        Content = WorkspaceLayout.Scroll(page);
        evidenceLease = DispatcherQueue.CreateTimer();
        evidenceLease.IsRepeating = false;
        evidenceLease.Interval = TimeSpan.FromSeconds(10);
        evidenceLease.Tick += (_, _) => ClearEvidence("Check the passage again for current access.");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(verdict, AutomationLiveSetting.Polite);
        page.Children.Add(WorkspaceLayout.Heading("Connected agents"));
        WorkspaceLayout.CollapseWhenEmpty(connection);
        WorkspaceLayout.CollapseWhenEmpty(status);
        WorkspaceLayout.CollapseWhenEmpty(instructions);
        var refresh = new Button { Content = "Refresh" };
        page.Children.Add(WorkspaceLayout.Card("Connection and access", connection,
            WorkspaceLayout.Actions(readScope, writeScope), WorkspaceLayout.Actions(connect, disconnect, refresh), status));
        page.Children.Add(WorkspaceLayout.Card("Agent catalog", agents, instructions, WorkspaceLayout.Actions(install, uninstall)));

        var evidence = new StackPanel { Spacing = 8 };
        evidence.Children.Add(claim);
        evidence.Children.Add(check);
        evidence.Children.Add(verdict);
        evidence.Children.Add(citations);
        var action = new StackPanel { Spacing = 8 };
        action.Children.Add(WorkspaceLayout.Note("Create an item in the local review queue."));
        action.Children.Add(title);
        action.Children.Add(body);
        action.Children.Add(preview);
        action.Children.Add(previewText);
        action.Children.Add(WorkspaceLayout.Actions(approve, cancel));
        var edit = new Button { Content = "Load selected custom agent" };
        publisher.Children.Add(edit);
        publisher.Children.Add(agentId);
        publisher.Children.Add(agentName);
        publisher.Children.Add(agentInstructions);
        publisher.Children.Add(WorkspaceLayout.Actions(agentRead, agentWrite));
        publisher.Children.Add(WorkspaceLayout.Actions(publish, revoke));
        var tabs = new Pivot();
        tabs.Resources["PivotHeaderItemFontSize"] = 14.0;
        tabs.Items.Add(new PivotItem { Header = "Evidence", Content = evidence });
        tabs.Items.Add(new PivotItem { Header = "Review queue", Content = action });
        var routines = new WorkspaceRoutinesPanel(client, account, key, canUse, serviceError, lifetime.Token);
        var routineTab = new PivotItem { Header = "Routines", Content = routines.Content };
        tabs.Items.Add(routineTab);
        tabs.SelectionChanged += async (_, _) =>
        {
            if (tabs.SelectedItem is PivotItem selected && selected == routineTab) await routines.Refresh();
        };
        var authorTab = new PivotItem { Header = "Publish agents", Content = publisher };
        page.Children.Add(WorkspaceLayout.Card(null, tabs));

        page.Loaded += async (_, _) =>
        {
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            double scale = page.XamlRoot.RasterizationScale;
            int width = Math.Min((int)(820 * scale), work.Width);
            int height = Math.Min((int)(860 * scale), work.Height);
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2,
                width, height));
            await Run(Refresh);
        };
        Closed += (_, _) =>
        {
            closed = true;
            evidenceLease.Stop();
            lifetime.Cancel();
            if (!busy) lifetime.Dispose();
        };
        refresh.Click += async (_, _) => await Run(Refresh);
        connect.Click += async (_, _) => await Run(async token =>
        {
            ClearEvidence();
            await client.Connect(account, key, Scopes(readScope, writeScope), token);
            ClearQueue();
            await Refresh(token);
        });
        disconnect.Click += async (_, _) =>
        {
            ClearEvidence();
            ClearQueue();
            catalog = null;
            routines.SetCatalog(null);
            await Run(async token =>
            {
                await client.Disconnect(account, key, token);
                await Refresh(token);
                status.Text = "Disconnected.";
            });
        };
        agents.SelectionChanged += (_, _) =>
        {
            ClearEvidence();
            instructions.Text = Selected?.Instructions ?? "";
            UpdateButtons();
        };
        claim.TextChanged += (_, _) => ClearEvidence();
        install.Click += async (_, _) => await ChangeAgent(installing: true);
        uninstall.Click += async (_, _) => await ChangeAgent(installing: false);
        check.Click += async (_, _) => await Run(CheckEvidence);
        preview.Click += async (_, _) => await Run(PreviewItem);
        approve.Click += async (_, _) => await Run(async token =>
        {
            if (queued is not { } item) return;
            var receipt = await client.Approve(account, key, item.Id, token);
            if (receipt.Id != item.Id || receipt.Destination != item.Destination || receipt.ItemNumber < 1)
                throw new InvalidDataException("The receipt does not match the approved preview.");
            ClearQueue();
            status.Text = $"Created queue item {receipt.ItemNumber}.";
        }, approval: true);
        cancel.Click += async (_, _) => await Run(async token =>
        {
            if (queued is not { } item) return;
            await client.Cancel(account, key, item.Id, token);
            ClearQueue();
            status.Text = "Preview cancelled.";
        });
        edit.Click += (_, _) =>
        {
            if (Selected is not { } agent || IsBuiltIn(agent.Id)) return;
            editBase = new(agent.Id, agent.Version);
            agentId.Text = agent.Id;
            agentName.Text = agent.Name;
            agentInstructions.Text = agent.Instructions;
            agentRead.IsChecked = (agent.Scopes & Read) != 0;
            agentWrite.IsChecked = (agent.Scopes & Write) != 0;
        };
        publish.Click += async (_, _) => await Run(async token =>
        {
            string id = agentId.Text.Trim();
            int version = editBase?.Id == id ? editBase.Version : 0;
            RejectProtected(agentName.Text, agentInstructions.Text);
            var published = await client.Publish(account, key, new(id, version, agentName.Text, agentInstructions.Text,
                Scopes(agentRead, agentWrite)), token);
            editBase = new(published.Id, published.Version);
            await Refresh(token);
            status.Text = $"Published {id} version {version + 1}.";
        });
        revoke.Click += async (_, _) => await Run(async token =>
        {
            if (Selected is not { } agent || IsBuiltIn(agent.Id) || agent.Revoked) return;
            var dialog = new ContentDialog
            {
                XamlRoot = page.XamlRoot, Title = $"Revoke {agent.Name} version {agent.Version}?",
                Content = "This removes the version from your group’s available agents.",
                PrimaryButtonText = "Revoke version", CloseButtonText = "Keep version",
                DefaultButton = ContentDialogButton.Close,
            };
            if (await WorkspaceLayout.ThemeDialog(page, dialog).ShowAsync() != ContentDialogResult.Primary ||
                token.IsCancellationRequested || !canUse()) return;
            await client.Revoke(account, key, new(agent.Id, agent.Version), token);
            await Refresh(token);
            status.Text = "Agent version revoked.";
        });
        UpdateButtons();

        async Task Refresh(CancellationToken token)
        {
            ClearEvidence();
            string? selected = Selected?.Id;
            var current = await client.Read(account, key, token);
            token.ThrowIfCancellationRequested();
            catalog = current;
            routines.SetCatalog(current);
            if (tabs.SelectedItem is PivotItem activeTab && activeTab == routineTab) await routines.Refresh();
            readScope.IsChecked = ((current.ConnectedScopes == ConnectorScope.None ? current.AllowedScopes : current.ConnectedScopes) & Read) != 0;
            writeScope.IsChecked = (current.ConnectedScopes & Write) != 0;
            connection.Text = current.ConnectedScopes == ConnectorScope.None ? "Internal library and review queue disconnected."
                : $"Connected scopes · {ScopeLabel(current.ConnectedScopes)}";
            var choices = current.Agents.Select(agent => new Choice(agent)).ToArray();
            agents.ItemsSource = choices;
            agents.SelectedItem = choices.FirstOrDefault(choice => choice.Agent.Id == selected) ?? choices.FirstOrDefault();
            if (current.CanPublish && !tabs.Items.Contains(authorTab)) tabs.Items.Add(authorTab);
            else if (!current.CanPublish) tabs.Items.Remove(authorTab);
        }

        async Task ChangeAgent(bool installing)
        {
            if (Selected is not { } agent) return;
            await Run(async token =>
            {
                if (installing) await client.Install(account, key, new(agent.Id, agent.Version), token);
                else await client.Remove(account, key, new(agent.Id, agent.Version), token);
                await Refresh(token);
            });
        }
    }

    private AgentDefinition? Selected => (agents.SelectedItem as Choice)?.Agent;
    private bool Installed => Selected is { Revoked: false } agent && catalog?.Installed.Contains(new(agent.Id, agent.Version)) == true;

    private async Task CheckEvidence(CancellationToken token)
    {
        if (Selected is not { } agent) return;
        string passage = claim.SelectedText.Length == 0 ? claim.Text : claim.SelectedText;
        ClearEvidence();
        RejectProtected(passage);
        var result = await client.Evidence(account, key, new(agent.Id, agent.Version, passage), token);
        token.ThrowIfCancellationRequested();
        if (closed || !canUse()) return;
        scopedClaim = passage;
        verdict.Text = result.Support switch
        {
            ClaimSupport.Supported => "Supporting passage found.",
            ClaimSupport.Conflicting => "Conflicting evidence found.",
            _ => "Insufficient evidence in the accessible library.",
        };
        foreach (var citation in result.Citations)
        {
            var open = new HyperlinkButton { Content = citation.Title };
            open.Click += async (_, _) => await Run(async sourceToken =>
            {
                if (scopedClaim != passage) return;
                try
                {
                    var source = await client.ReadSource(account, key, citation.SourceId, sourceToken);
                    if (scopedClaim != passage || closed || sourceToken.IsCancellationRequested || !canUse()) return;
                    var dialog = new ContentDialog
                    {
                        XamlRoot = page.XamlRoot, Title = source.Title, CloseButtonText = "Close",
                        Content = new ScrollViewer { MaxHeight = 340, Content = new TextBlock { Text = source.Text,
                            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true } },
                    };
                    // The server has checked access again. Close the source when this short view lease ends.
                    void Expire(DispatcherQueueTimer _, object __) => dialog.Hide();
                    evidenceLease.Tick += Expire;
                    try { await WorkspaceLayout.ThemeDialog(page, dialog).ShowAsync(); }
                    finally { evidenceLease.Tick -= Expire; }
                }
                catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
                {
                    ClearEvidence("Source access changed. Check the passage again.");
                }
            });
            citations.Children.Add(open);
            citations.Children.Add(new TextBlock
            {
                Text = (citation.Conflicts ? "Conflicts · " : "Supports · ") + citation.Passage,
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            });
        }
        evidenceLease.Stop();
        evidenceLease.Start();
    }

    private async Task PreviewItem(CancellationToken token)
    {
        if (Selected is not { } agent) return;
        string itemTitle = title.Text;
        string itemBody = body.Text;
        RejectProtected(itemTitle, itemBody);
        var value = await client.Preview(account, key, new(agent.Id, agent.Version, itemTitle, itemBody), token);
        token.ThrowIfCancellationRequested();
        if (closed || !canUse()) return;
        if (value.Id == Guid.Empty || value.Destination != QueuePreview.LocalDestination ||
            value.Title != itemTitle || value.Body != itemBody)
            throw new InvalidDataException("The service returned a different action.");
        queued = value;
        previewText.Text = $"{value.Destination}\n{value.Title}\n{value.Body}";
    }

    private async Task Run(Func<CancellationToken, Task> operation, bool approval = false)
    {
        if (busy || closed || !canUse()) return;
        busy = true;
        status.Text = "";
        UpdateButtons();
        var token = lifetime.Token;
        try { await operation(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is ProtectedTextException || serviceError(error))
        {
            if (!closed && canUse())
            {
                if (error is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Forbidden or
                    HttpStatusCode.Unauthorized or HttpStatusCode.Gone })
                {
                    ClearEvidence();
                    ClearQueue();
                }
                status.Text = error switch
                {
                    ProtectedTextException => "This text contains information protected by your work policy.",
                    HttpRequestException { StatusCode: HttpStatusCode.BadRequest } => "Check the required fields and their lengths.",
                    HttpRequestException { StatusCode: HttpStatusCode.Conflict } => "The current version or approval state changed. Refresh and try again.",
                    HttpRequestException { StatusCode: HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized } => "This account or scope does not allow that request.",
                    HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone } => "The source or preview is no longer available.",
                    _ => approval && queued is not null
                        ? "Couldn’t confirm approval. Retry this preview to check the same queue item."
                        : "The connected service is unavailable. Try again.",
                };
            }
        }
        finally
        {
            busy = false;
            if (closed) lifetime.Dispose();
            else UpdateButtons();
        }
    }

    private void ClearEvidence(string message = "")
    {
        scopedClaim = null;
        evidenceLease.Stop();
        verdict.Text = message;
        citations.Children.Clear();
    }

    private void ClearQueue()
    {
        queued = null;
        previewText.Text = "";
    }

    private void UpdateButtons()
    {
        bool ready = !busy && canUse();
        bool editing = ready && queued is null;
        bool connected = catalog is { ConnectedScopes: not ConnectorScope.None };
        ConnectorScope allowed = catalog?.AllowedScopes ?? ConnectorScope.None;
        connect.IsEnabled = editing && allowed != ConnectorScope.None;
        readScope.IsEnabled = editing && (allowed & Read) != 0;
        writeScope.IsEnabled = editing && (allowed & Write) != 0;
        if ((allowed & Read) == 0) readScope.IsChecked = false;
        if ((allowed & Write) == 0) writeScope.IsChecked = false;
        disconnect.IsEnabled = ready && connected;
        agents.IsEnabled = editing;
        install.IsEnabled = editing && !Installed && Selected is { Revoked: false };
        uninstall.IsEnabled = editing && Installed;
        claim.IsEnabled = title.IsEnabled = body.IsEnabled = editing;
        check.IsEnabled = editing && CanRun(Read);
        preview.IsEnabled = editing && CanRun(Write);
        approve.IsEnabled = cancel.IsEnabled = ready && queued is not null;
        publish.IsEnabled = editing && catalog?.CanPublish == true;
        revoke.IsEnabled = publish.IsEnabled && Selected is { Revoked: false } agent && !IsBuiltIn(agent.Id);
    }

    private bool CanRun(ConnectorScope scope) =>
        Installed && Selected is { } agent && (agent.Scopes & scope) == scope &&
        ((catalog?.ConnectedScopes ?? ConnectorScope.None) & scope) == scope;

    private void RejectProtected(params string[] texts)
    {
        if (texts.Any(isProtected)) throw new ProtectedTextException();
    }

    private static bool IsBuiltIn(string id) => id is AgentDefinition.BuiltInId or AgentDefinition.QueueAgentId;
    private static ConnectorScope Scopes(CheckBox read, CheckBox write) =>
        (read.IsChecked == true ? Read : ConnectorScope.None) | (write.IsChecked == true ? Write : ConnectorScope.None);
    private static string ScopeLabel(ConnectorScope scopes) => scopes switch
    {
        Read => "Read internal evidence",
        Write => "Create review queue items",
        _ => "Read internal evidence and create review queue items",
    };

    private static TextBlock Message() => new() { TextWrapping = TextWrapping.Wrap };
    private static TextBox Input(string header, int limit, bool multiline = false) => new()
    {
        Header = header, MaxLength = limit, AcceptsReturn = multiline,
        TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
        MinHeight = multiline ? 75 : 0, MaxHeight = multiline ? 160 : double.PositiveInfinity,
    };

    private sealed record Choice(AgentDefinition Agent)
    {
        public override string ToString() =>
            $"{Agent.Name} · v{Agent.Version}{(Agent.Revoked ? " · Revoked" : "")} · {ScopeLabel(Agent.Scopes)}";
    }

    private sealed class ProtectedTextException : Exception
    {
    }
}
