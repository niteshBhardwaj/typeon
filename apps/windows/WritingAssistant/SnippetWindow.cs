using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using TypeOn.Preferences;
using TypeOn.Snippets;
using Windows.Graphics;
using WritingAssistant.Engine;
using WritingAssistant.Focus;
using FocusState = Microsoft.UI.Xaml.FocusState;
using VirtualKey = Windows.System.VirtualKey;

namespace WritingAssistant;

internal sealed partial class SnippetWindow : LauncherToolWindow
{
    private readonly SnippetLibrary library;
    private readonly PreferenceAccount? account;
    private readonly Func<PreferenceAccount, string> readKey;
    private readonly CultureInfo locale;
    private SnippetInsertion? insertion;
    private readonly Func<bool> canInsert;
    private readonly Action<string> record;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherQueueTimer refreshTimer;
    private readonly StackPanel root = WorkspaceLayout.ToolPage();
    private readonly StackPanel browse = new() { Spacing = 9 };
    private readonly StackPanel editor = new() { Spacing = 9 };
    private readonly ContentControl browseSurface = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl editorSurface = new() { IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ComboBox collection = new() { Header = "Collection", HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBox search = new() { Header = "Find by name or keyword", MaxLength = 80 };
    private readonly ListBox results = new() { MaxHeight = 144 };
    private readonly TextBlock emptyResults = WorkspaceLayout.Note("");
    private readonly StackPanel fields = new() { Spacing = 8 };
    private readonly TextBlock preview = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button commit = new() { IsEnabled = false };
    private readonly Button create = new() { Content = "New snippet" };
    private readonly Button edit = new() { Content = "Edit selected" };
    private readonly Button save;
    private Snippet? incoming;
    private readonly StackPanel comparison = new() { Spacing = 6, Visibility = Visibility.Collapsed };
    private readonly TextBlock sharedText = new() { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
    private readonly Button merge = new() { Content = "Continue with my edits" };
    private readonly StackPanel personalCopy = new() { Spacing = 6 };
    private readonly TextBox copyKeyword = new() { Header = "Personal keyword", MaxLength = 32 };
    private readonly TextBlock copyStatus = WorkspaceLayout.Note("");
    private readonly Button retryCollection = new() { Content = "Retry connection", Visibility = Visibility.Collapsed };
    private readonly TextBox name = new() { Header = "Name", MaxLength = 80 };
    private readonly TextBox keyword = new() { Header = "Keyword", MaxLength = 32 };
    private readonly TextBox template = new() { Header = "Template", MaxLength = 2048, AcceptsReturn = true, MinHeight = 76,
        TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
    private SnippetGroup[] groups = [];
    private Snippet[] personal = [];
    private Snippet? selected;
    private Snippet? editing;
    private SnippetTemplate? parsed;
    private DateOnly previewDate;
    private bool changingCollection;
    private bool changingResults;
    private bool refreshing;
    private int sharedRefreshVersion;
    private int personalRefreshVersion;
    private bool working;
    private bool closed;
    private bool activated;

    public SnippetWindow(SnippetLibrary library, PreferenceAccount? account, Func<PreferenceAccount, string> readKey, CultureInfo locale,
        SnippetInsertion? insertion, Func<bool> canInsert, Action<string> record, bool startCreating)
    {
        this.library = library;
        this.account = account;
        this.readKey = readKey;
        this.locale = locale;
        this.insertion = insertion;
        this.canInsert = canInsert;
        this.record = record;
        Title = "TypeOn Snippets";
        Content = WorkspaceLayout.Scroll(root);
        root.Loaded += (_, _) =>
        {
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            double scale = root.XamlRoot?.RasterizationScale ?? 1;
            int width = Math.Min((int)(520 * scale), area.Width);
            int height = Math.Min((int)(690 * scale), area.Height);
            AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
        };
        root.Children.Add(WorkspaceLayout.Heading("Snippets"));
        browseSurface.Content = browse;
        editorSurface.Content = editor;
        WorkspaceLayout.CollapseWhenEmpty(status);
        root.Children.Add(WorkspaceLayout.Card(null, collection, browseSurface, editorSurface, status));
        AutomationProperties.SetName(results, "Snippets");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var close = new Button { Content = "Close" };
        close.Click += (_, _) => Dismiss();
        AutomationProperties.SetAutomationId(search, "SnippetSearch");
        AutomationProperties.SetAutomationId(collection, "SnippetCollection");
        AutomationProperties.SetAutomationId(retryCollection, "RetrySnippetCollection");
        AutomationProperties.SetAutomationId(emptyResults, "SnippetEmpty");
        AutomationProperties.SetLiveSetting(emptyResults, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(create, "NewSnippet");
        create.Style = WorkspaceLayout.Style("PagePrimaryButtonStyle");
        browse.Children.Add(search);
        browse.Children.Add(emptyResults);
        browse.Children.Add(results);
        browse.Children.Add(WorkspaceLayout.Actions(create, edit));
        AddImportControls();
        browse.Children.Add(fields);
        browse.Children.Add(preview);
        commit.Content = insertion is null ? "Copy snippet" : "Insert snippet";
        AutomationProperties.SetAutomationId(commit, insertion is null ? "CopySnippet" : "InsertSnippet");
        browse.Children.Add(WorkspaceLayout.Actions(commit, close));
        save = new Button { Content = "Save snippet", Style = WorkspaceLayout.Style("PagePrimaryButtonStyle") };
        var cancel = new Button { Content = "Cancel editing" };
        AutomationProperties.SetAutomationId(cancel, "CancelSnippet");
        AutomationProperties.SetAutomationId(name, "SnippetName");
        AutomationProperties.SetAutomationId(keyword, "SnippetKeyword");
        AutomationProperties.SetAutomationId(template, "SnippetTemplate");
        AutomationProperties.SetAutomationId(save, "SaveSnippet");
        AutomationProperties.SetAutomationId(status, "SnippetStatus");
        AutomationProperties.SetAutomationId(edit, "EditSnippet");
        editor.Children.Add(name);
        editor.Children.Add(keyword);
        AutomationProperties.SetAutomationId(merge, "MergeSnippet");
        AutomationProperties.SetAutomationId(sharedText, "LatestSnippet");
        comparison.Children.Add(sharedText);
        comparison.Children.Add(merge);
        var keep = new Button { Content = "Save personal copy" };
        AutomationProperties.SetAutomationId(keep, "SavePersonalCopy");
        AutomationProperties.SetAutomationId(copyKeyword, "PersonalCopyKeyword");
        AutomationProperties.SetAutomationId(copyStatus, "PersonalCopyStatus");
        AutomationProperties.SetLiveSetting(copyStatus, AutomationLiveSetting.Polite);
        WorkspaceLayout.CollapseWhenEmpty(copyStatus);
        personalCopy.Children.Add(WorkspaceLayout.Note("Keep your edits on this device without changing the shared snippet."));
        personalCopy.Children.Add(copyKeyword);
        personalCopy.Children.Add(keep);
        personalCopy.Children.Add(copyStatus);
        comparison.Children.Add(personalCopy);
        keep.Click += async (_, _) => await SavePersonalCopy();
        var versions = new Grid { ColumnSpacing = 0, RowSpacing = 8 };
        versions.ColumnDefinitions.Add(new ColumnDefinition());
        versions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        versions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        versions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        versions.Children.Add(comparison);
        versions.Children.Add(template);
        void ArrangeVersions()
        {
            bool wide = versions.ActualWidth >= 580 && comparison.Visibility == Visibility.Visible;
            versions.ColumnSpacing = wide ? 12 : 0;
            versions.ColumnDefinitions[1].Width = wide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            Grid.SetRow(template, wide ? 0 : 1);
            Grid.SetColumn(template, wide ? 1 : 0);
        }
        versions.SizeChanged += (_, _) => ArrangeVersions();
        comparison.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => ArrangeVersions());
        editor.Children.Add(versions);
        merge.Click += (_, _) =>
        {
            if (working || !CanEdit || incoming is not { } latest || editing?.Id != latest.Id ||
                retryCollection.Visibility == Visibility.Visible ||
                !groups.Any(g => g.Id == GroupId && g.Snippets.Contains(latest))) return;
            // Rebase only after an explicit choice. Save still checks the server version.
            editing = latest;
            ClearComparison();
            save.IsEnabled = true;
            status.Text = "Your edits are based on the latest version. Review them before saving.";
            template.Focus(FocusState.Programmatic);
        };
        AddTemplateBuilder();
        editor.Children.Add(WorkspaceLayout.Actions(save, retryCollection, cancel));
        editor.Visibility = Visibility.Collapsed;

        collection.SelectionChanged += (_, _) =>
        {
            if (!changingCollection)
            {
                EndEdit();
                ClearImportReport();
                UpdateResults();
            }
        };
        search.TextChanged += (_, _) => UpdateResults();
        results.SelectionChanged += (_, _) =>
        {
            if (!changingResults)
                Select(results.SelectedItem as Snippet);
        };
        create.Click += (_, _) => StartEdit(null);
        edit.Click += (_, _) => StartEdit(selected);
        save.Click += async (_, _) => await Save();
        retryCollection.Click += async (_, _) => await RefreshGroups();
        cancel.Click += (_, _) =>
        {
            bool disconnected = retryCollection.Visibility == Visibility.Visible;
            EndEdit();
            if (disconnected) SetGroups([]);
            status.Text = "";
        };
        commit.Click += async (_, _) => await Commit();
        root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(HandleKey), true);
        refreshTimer = DispatcherQueue.CreateTimer();
        refreshTimer.Interval = TimeSpan.FromSeconds(15);
        refreshTimer.Tick += async (_, _) => await RefreshGroups();
        Closed += (_, _) =>
        {
            closed = true;
            this.insertion?.Revoke();
            refreshTimer.Stop();
            lifetime.Cancel();
        };
        SetGroups([]);
        _ = LoadPersonal();
        if (startCreating)
            StartEdit(null);
        Activated += OnFirstActivation;
        if (account is not null)
        {
            refreshTimer.Start();
            _ = RefreshGroups();
        }
    }

    private void OnFirstActivation(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
            return;
        activated = true;
        Activated -= OnFirstActivation;
        Activated += (_, activation) =>
        {
            if (activation.WindowActivationState == WindowActivationState.Deactivated && insertion is not null && !working)
                Close();
        };
        DispatcherQueue.TryEnqueue(() =>
        {
            if (closed)
                return;
            (editor.Visibility == Visibility.Visible ? name : search).Focus(FocusState.Programmatic);
        });
    }

    internal override void FocusHostedTool()
    {
        activated = true;
        var field = editor.Visibility == Visibility.Visible ? name : search;
        WorkspaceLayout.FocusAfterLayout(field, () => !closed && LauncherHost != 0);
    }

    public void CheckDormantDraft(FocusObservation observation)
    {
        if (closed || activated || insertion is null || observation.State == WritingAssistant.Focus.FocusState.SelfOwned)
            return;
        if (observation.Paragraph is not { } draft || draft.Field != insertion.Snapshot.Field || draft.Text != insertion.Snapshot.Text)
            Close();
    }

    private string? GroupId => collection.SelectedItem as string is { } label && collection.SelectedIndex > 0 ? label : null;
    private bool CanEdit => GroupId is not { } group || groups.Any(item => item.Id == group && item.CanEdit);

    private void SetGroups(SnippetGroup[] replacement)
    {
        bool changed = groups.Length != replacement.Length || groups.Zip(replacement).Any(pair =>
            pair.First.Id != pair.Second.Id || pair.First.CanEdit != pair.Second.CanEdit ||
            !pair.First.Snippets.SequenceEqual(pair.Second.Snippets));
        if (collection.ItemsSource is not null && !changed)
            return;
        string? current = GroupId;
        bool stillMember = current is null || replacement.Any(item => item.Id == current);
        groups = replacement;
        changingCollection = true;
        collection.ItemsSource = new[] { "Personal · on this device" }.Concat(groups.Select(item => item.Id)).ToArray();
        collection.SelectedIndex = current is not null && stillMember ? Array.FindIndex(groups, item => item.Id == current) + 1 : 0;
        changingCollection = false;
        if (editor.Visibility == Visibility.Visible && (!stillMember || !CanEdit))
        {
            EndEdit();
            status.Text = "You no longer have permission to edit this collection.";
        }
        if (!stillMember || !CanEdit)
            ClearImportReport();
        UpdateResults();
    }

    private async Task LoadPersonal()
    {
        // Another window can hold the file mutex for seconds. Let search and
        // navigation work, and never overwrite a newer save or import result.
        int version = ++personalRefreshVersion;
        try
        {
            var loaded = await Task.Run(() => library.Personal(account), lifetime.Token);
            if (closed || version != personalRefreshVersion)
                return;
            personal = loaded;
            if (GroupId is null)
                UpdateResults();
        }
        catch (Exception error) when (IsLibraryError(error))
        {
            if (!closed && version == personalRefreshVersion && GroupId is null)
                status.Text = "TypeOn couldn’t load your personal snippets.";
        }
    }

    private async Task RefreshGroups(bool force = false)
    {
        if (closed || working || refreshing && !force || account is null)
            return;
        await RefreshCatalog(account);
    }

    private async Task RefreshCatalog(PreferenceAccount account)
    {
        refreshing = true;
        int version = ++sharedRefreshVersion;
        try
        {
            var catalog = await library.ReadShared(account, readKey(account), lifetime.Token);
            if (!closed && version == sharedRefreshVersion)
            {
                SetGroups(catalog.Groups);
                if (editor.Visibility == Visibility.Visible && GroupId is { } id)
                {
                    bool recovered = retryCollection.Visibility == Visibility.Visible;
                    bool restoreFocus = retryCollection.FocusState != FocusState.Unfocused;
                    retryCollection.Visibility = Visibility.Collapsed;
                    var latest = groups.First(group => group.Id == id).Snippets.FirstOrDefault(item => item.Id == editing?.Id);
                    save.IsEnabled = editing is null || latest == editing;
                    if (!save.IsEnabled)
                    {
                        if (incoming != latest)
                        {
                            copyKeyword.Text = keyword.Text;
                            copyStatus.Text = "";
                        }
                        incoming = latest;
                        comparison.Visibility = Visibility.Visible;
                        merge.Visibility = latest is null ? Visibility.Collapsed : Visibility.Visible;
                        personalCopy.Visibility = merge.Visibility;
                        sharedText.Text = latest is null ? "The shared entry was deleted. Your text is retained below." :
                            $"Latest shared version {latest.Version} - {latest.Name} ({latest.Keyword})\n{latest.Template}";
                        status.Text = latest is null ? "This snippet was removed. Saving is disabled." :
                            "This snippet changed. Compare the latest version with your edits below, then choose how to continue.";
                    }
                    else
                    {
                        ClearComparison();
                        if (recovered) status.Text = "Reconnected. Review your edits before saving.";
                    }
                    if (restoreFocus)
                        template.Focus(FocusState.Programmatic);
                }
            }
        }
        catch (Exception error) when (IsLibraryError(error))
        {
            if (!closed && version == sharedRefreshVersion)
            {
                if (GroupId is not null && editor.Visibility == Visibility.Visible &&
                    error is OperationCanceledException or HttpRequestException
                    { StatusCode: null or System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests or >= System.Net.HttpStatusCode.InternalServerError })
                {
                    save.IsEnabled = false;
                    retryCollection.Visibility = Visibility.Visible;
                    personalCopy.Visibility = Visibility.Collapsed;
                    status.Text = "Cannot reach the shared collection. Your edits are still here. Reconnect before saving.";
                    return;
                }
                SetGroups([]);
                status.Text = "Shared snippets are unavailable. Personal snippets are available on this device.";
            }
        }
        finally
        {
            if (version == sharedRefreshVersion)
                refreshing = false;
        }
    }

    private void UpdateResults(Guid? preferred = null)
    {
        Snippet[] source = GroupId is { } group ? groups.FirstOrDefault(item => item.Id == group)?.Snippets ?? [] : personal;
        string query = search.Text.Trim();
        Guid? id = preferred ?? selected?.Id;
        var filtered = source.Where(item => item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            item.Keyword.Contains(query, StringComparison.OrdinalIgnoreCase)).OrderBy(item => item.Name).ToArray();
        results.Visibility = filtered.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyResults.Visibility = filtered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        emptyResults.Text = filtered.Length > 0 ? "" : query.Length > 0
            ? "No matches. Try a different name or keyword."
            : GroupId is null ? "Save a phrase you use often. Give it a keyword so you can find it while writing."
            : "There are no snippets in this collection.";
        Snippet? next = filtered.FirstOrDefault(item => item.Id == id) ?? filtered.FirstOrDefault();
        changingResults = true;
        results.ItemsSource = filtered;
        results.SelectedItem = next;
        changingResults = false;
        Select(next);
        create.IsEnabled = CanEdit;
        edit.IsEnabled = CanEdit && next is not null;
        UpdateImportControls();
    }

    private void Select(Snippet? item)
    {
        if (item == selected)
            return;
        selected = item;
        parsed = null;
        values.Clear();
        fields.Children.Clear();
        if (item is not null)
        {
            try { parsed = item.Validate(); }
            catch (InvalidDataException error) { status.Text = error.Message; }
        }
        previewDate = DateOnly.FromDateTime(DateTime.Now);
        foreach (var field in parsed?.Fields ?? [])
        {
            if (field.Choices.Length == 0)
            {
                var input = new TextBox { Header = field.Name, MaxLength = 256 };
                input.TextChanged += (_, _) => { values[field.Name] = input.Text; UpdatePreview(); };
                fields.Children.Add(input);
            }
            else
            {
                var input = new ComboBox { Header = field.Name, ItemsSource = field.Choices, HorizontalAlignment = HorizontalAlignment.Stretch };
                input.SelectionChanged += (_, _) => { values[field.Name] = input.SelectedItem as string ?? ""; UpdatePreview(); };
                fields.Children.Add(input);
            }
        }
        edit.IsEnabled = CanEdit && item is not null;
        UpdatePreview();
    }

    private string? Expansion() => parsed?.Render(values, previewDate, locale);

    private void UpdatePreview()
    {
        string? text = Expansion();
        preview.Text = text ?? (selected is null ? "" : "Fill all fields to preview the snippet.");
        commit.IsEnabled = !working && text is not null && (insertion is null || text.IndexOfAny(['\r', '\n', '\t']) < 0);
        if (insertion is not null && text?.IndexOfAny(['\r', '\n', '\t']) >= 0)
            preview.Text += "\n\nThis field supports single-line insertion. Open Snippets from TypeOn to copy multiline text.";
    }

    private void StartEdit(Snippet? item)
    {
        if (working || !CanEdit)
            return;
        editing = item;
        name.Text = item?.Name ?? "";
        keyword.Text = item?.Keyword ?? "";
        template.Text = item?.Template ?? "";
        editor.Visibility = Visibility.Visible;
        browse.Visibility = Visibility.Collapsed;
        collection.IsEnabled = false;
        status.Text = "";
        name.Focus(FocusState.Programmatic);
    }

    private readonly TextBox fieldName = new() { Header = "Field name", MaxLength = 32 };
    private readonly TextBox fieldOptions = new() { Header = "Choices (optional, one per line)",
        MaxLength = 1024, AcceptsReturn = true, MaxHeight = 140, TextWrapping = TextWrapping.Wrap };

    private void AddTemplateBuilder()
    {
        var example = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxLines = 4 };
        var add = new Button { Content = "Insert field" };
        var date = new Button { Content = "Insert date" };
        var builder = new Expander
        {
            Header = "Add a field, choice or date",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 8, Children =
            {
                fieldName, fieldOptions, WorkspaceLayout.Actions(add, date),
                WorkspaceLayout.Note("Advanced syntax: {{name}}, {{choice|First|Second}}, {{date}}. Escape braces, pipes or backslashes with a backslash.")
            } }
        };
        AutomationProperties.SetAutomationId(builder, "SnippetBuilder");
        AutomationProperties.SetAutomationId(fieldName, "SnippetFieldName");
        AutomationProperties.SetAutomationId(fieldOptions, "SnippetChoices");
        AutomationProperties.SetAutomationId(add, "InsertSnippetField");
        AutomationProperties.SetAutomationId(date, "InsertSnippetDate");
        AutomationProperties.SetAutomationId(example, "SnippetExample");
        editor.Children.Add(builder);
        editor.Children.Add(example);
        editor.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (editor.Visibility != Visibility.Visible)
            {
                fieldName.Text = fieldOptions.Text = example.Text = "";
                builder.IsExpanded = false;
            }
        });
        template.TextChanged += (_, _) =>
        {
            if (template.Text.Length == 0) { example.Text = ""; return; }
            try
            {
                var syntax = SnippetTemplate.Parse(template.Text);
                var defaults = syntax.Fields.ToDictionary(f => f.Name, f => f.Choices.FirstOrDefault() ?? $"[{f.Name}]");
                example.Text = "Preview: " + (syntax.Render(defaults, DateOnly.FromDateTime(DateTime.Now), locale)
                    ?? "This example exceeds the output limit.");
            }
            catch (InvalidDataException ex) { example.Text = ex.Message; }
        };
        static string Escape(string s) => s.Replace("\\", "\\\\").Replace("|", "\\|").Replace("{", "\\{").Replace("}", "\\}");
        void Insert(string token)
        {
            int at = template.SelectionStart;
            var next = template.Text.Remove(at, template.SelectionLength).Insert(at, token);
            try { SnippetTemplate.Parse(next); }
            catch (InvalidDataException ex) { status.Text = ex.Message; return; }
            template.SelectedText = token;
            template.Select(at + token.Length, 0);
            fieldName.Text = fieldOptions.Text = status.Text = "";
            builder.IsExpanded = false;
            template.Focus(FocusState.Programmatic);
        }
        add.Click += (_, _) =>
        {
            string key = fieldName.Text.Trim();
            if (key == "date" || key.Length == 0)
            {
                status.Text = "Enter a field name other than date.";
                return;
            }
            var entries = fieldOptions.Text.Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            Insert("{{" + Escape(key) + string.Concat(entries.Select(item => "|" + Escape(item))) + "}}");
        };
        date.Click += (_, _) => Insert("{{date}}");
    }

    private void ClearComparison()
    {
        incoming = null;
        copyKeyword.Text = copyStatus.Text = "";
        comparison.Visibility = Visibility.Collapsed;
        sharedText.Text = "";
    }

    private async Task SavePersonalCopy()
    {
        if (closed || working || !CanEdit || account is null || GroupId is not { } group ||
            incoming is not { } latest || editing?.Id != latest.Id || retryCollection.Visibility == Visibility.Visible)
            return;
        var copy = new Snippet(Guid.NewGuid(), name.Text.Trim(), copyKeyword.Text.Trim(), template.Text, 0);
        SetWorking(true);
        copyStatus.Text = "Checking collection access…";
        try
        {
            // A conflict can stay open across a permission or membership change.
            // Only the catalog is requested. Never publish the personal draft.
            await RefreshCatalog(account);
            if (closed || GroupId != group || !CanEdit || incoming != latest ||
                retryCollection.Visibility == Visibility.Visible)
            {
                if (!closed && incoming is not null) copyStatus.Text = "Copy not saved. Check the shared version and access first.";
                return;
            }
            var saved = await Task.Run(() => library.SavePersonal(account, copy), lifetime.Token);
            if (closed) return;
            personalRefreshVersion++;
            personal = saved;
            copyStatus.Text = $"Saved ‘{copy.Keyword}’ in Personal. The shared snippet is unchanged.";
        }
        catch (Exception error) when (IsLibraryError(error))
        {
            if (closed) return;
            copyStatus.Text = error is InvalidDataException ? error.Message : "Couldn’t save a personal copy. Check access and try again.";
        }
        finally
        {
            if (!closed)
            {
                SetWorking(false);
                if (incoming == latest && personalCopy.Visibility == Visibility.Visible)
                    WorkspaceLayout.FocusAfterLayout(copyKeyword, () => !closed && incoming == latest && !working);
            }
        }
    }

    private void EndEdit()
    {
        ClearComparison();
        bool wasEditing = editor.Visibility == Visibility.Visible;
        retryCollection.Visibility = Visibility.Collapsed;
        save.IsEnabled = true;
        editing = null;
        name.Text = keyword.Text = template.Text = "";
        editor.Visibility = Visibility.Collapsed;
        browse.Visibility = Visibility.Visible;
        collection.IsEnabled = !working;
        if (wasEditing)
            WorkspaceLayout.FocusAfterLayout(search, () => !closed && browse.Visibility == Visibility.Visible);
    }

    private async Task Save()
    {
        if (working || !CanEdit || !save.IsEnabled || editor.Visibility != Visibility.Visible)
            return;
        var draft = new Snippet(editing?.Id ?? Guid.NewGuid(), name.Text.Trim(), keyword.Text.Trim(), template.Text, editing?.Version ?? 0);
        SetWorking(true);
        try
        {
            if (GroupId is { } group && account is not null)
                await library.Publish(account, readKey(account), group, draft, lifetime.Token);
            else
            {
                var saved = await Task.Run(() => library.SavePersonal(account, draft), lifetime.Token);
                personalRefreshVersion++;
                personal = saved;
            }
            if (closed)
                return;
            EndEdit();
            search.Text = "";
            status.Text = "Snippet saved.";
            record("SnippetSaved");
        }
        catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            if (!closed)
                status.Text = "Checking the latest shared version. Your edits are still here.";
        }
        catch (Exception error) when (IsLibraryError(error))
        {
            if (!closed)
                status.Text = error is InvalidDataException ? error.Message : "TypeOn couldn’t save the snippet. Check the collection, keyword and connection.";
        }
        finally
        {
            if (!closed)
                SetWorking(false);
        }
        if (closed)
            return;
        await RefreshGroups();
        if (!closed && editor.Visibility == Visibility.Visible && GroupId is { } current && save.IsEnabled &&
            groups.FirstOrDefault(g => g.Id == current) is { } latest &&
            SnippetLibrary.Conflict(latest.Snippets, draft) is { } reason)
            status.Text = reason;
        if (!closed)
            UpdateResults(draft.Id);
    }

    private async Task Commit()
    {
        if (working || !commit.IsEnabled || selected is not { } item || Expansion() is not { } text)
            return;
        SetWorking(true);
        try
        {
            if (GroupId is { } group && account is not null)
            {
                var catalog = await library.ReadShared(account, readKey(account), lifetime.Token);
                if (closed)
                    return;
                SetGroups(catalog.Groups);
                if (!catalog.Groups.Any(entry => entry.Id == group && entry.Snippets.Contains(item)))
                {
                    status.Text = "This shared snippet changed or is no longer available.";
                    return;
                }
            }
            if (insertion is not { } destination)
            {
                status.Text = WritingClipboard.TryCopy(text)
                    ? "Snippet copied." : "The clipboard is unavailable. Try again.";
                return;
            }
            var picker = SurfaceHandle;
            EditOutcome outcome = await destination.ApplyFromPickerAsync(text, picker,
                () => !closed && picker == SurfaceHandle && canInsert());
            record("Snippet" + outcome);
            if (closed)
                return;
            if (outcome == EditOutcome.Applied)
            {
                Close();
                return;
            }
            destination.Revoke();
            insertion = null;
            commit.Content = "Copy snippet";
            AutomationProperties.SetAutomationId(commit, "CopySnippet");
            status.Text = outcome == EditOutcome.Unconfirmed
                ? "Check the draft before pasting. TypeOn couldn't confirm the insertion."
                : "Couldn't insert into the original field. Copy the snippet or reopen the picker in your draft.";
        }
        catch (Exception error) when (IsLibraryError(error))
        {
            if (!closed)
            {
                if (GroupId is not null)
                    SetGroups([]);
                status.Text = "TypeOn couldn’t verify or use this snippet.";
            }
        }
        finally
        {
            if (!closed)
                SetWorking(false);
        }
    }

    private void SetWorking(bool value)
    {
        // An earlier periodic read must not reset the editor or replace a
        // freshly verified catalog while a command is in progress.
        if (value && refreshing)
        {
            sharedRefreshVersion++;
            refreshing = false;
        }
        working = value;
        collection.IsEnabled = !value && editor.Visibility != Visibility.Visible;
        browseSurface.IsEnabled = editorSurface.IsEnabled = !value;
        UpdatePreview();
    }

    private async void HandleKey(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            Dismiss();
        }
        else if (args.Key == VirtualKey.Enter && editor.Visibility == Visibility.Collapsed && commit.IsEnabled &&
            (search.FocusState != FocusState.Unfocused || results.FocusState != FocusState.Unfocused))
        {
            args.Handled = true;
            await Commit();
        }
    }

    private void Dismiss()
    {
        if (insertion is not null)
            NativeEditHost.TryRestore(insertion.Snapshot, SurfaceHandle);
        record("SnippetCancelled");
        Close();
    }

    private static bool IsLibraryError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or System.Text.Json.JsonException or HttpRequestException or OperationCanceledException or ArgumentException
        or System.Runtime.InteropServices.COMException;
}
