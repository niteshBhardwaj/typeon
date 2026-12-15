using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using TypeOn.Snippets;

namespace WritingAssistant;

internal sealed partial class SnippetWindow
{
    private readonly Button importFile = new() { Content = "Import JSON file" };
    private readonly Button undoImport = new() { Content = "Undo import", Visibility = Visibility.Collapsed };
    private readonly TextBlock importSummary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox importRows = new() { MaxHeight = 150, Visibility = Visibility.Collapsed };
    private Guid? importReceipt;

    private void AddImportControls()
    {
        if (insertion is not null)
            return;
        AutomationProperties.SetName(importRows, "Import result by row");
        AutomationProperties.SetLiveSetting(importSummary, AutomationLiveSetting.Polite);
        ScrollViewer.SetHorizontalScrollMode(importRows, ScrollMode.Disabled);
        ScrollViewer.SetHorizontalScrollBarVisibility(importRows, ScrollBarVisibility.Disabled);
        browse.Children.Add(WorkspaceLayout.Actions(importFile, undoImport));
        browse.Children.Add(importSummary);
        browse.Children.Add(importRows);
        importFile.Click += async (_, _) => await PickImport();
        undoImport.Click += async (_, _) => await UndoImport();
    }

    private void ClearImportReport()
    {
        importReceipt = null;
        importSummary.Text = "";
        importRows.ItemsSource = null;
        importRows.Visibility = Visibility.Collapsed;
        UpdateImportControls();
    }

    private void UpdateImportControls()
    {
        importFile.IsEnabled = CanEdit;
        undoImport.Visibility = importReceipt.HasValue && CanEdit ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task PickImport()
    {
        if (working || !CanEdit)
            return;
        string? group = GroupId;
        SetWorking(true);
        try
        {
            var picker = new FileOpenPicker(SurfaceId);
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (file is null || closed || GroupId != group)
                return;

            SnippetImport import;
            await using (var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 8192, useAsync: true))
                import = await SnippetImport.ReadAsync(stream, lifetime.Token);
            if (closed || GroupId != group || !CanEdit)
                return;
            var result = group is not null && account is not null
                ? await library.ImportShared(account, readKey(account), group, import, lifetime.Token)
                : await Task.Run(() => library.ImportPersonal(account, import), lifetime.Token);
            if (closed || GroupId != group)
                return;
            int accepted = result.Rows.Count(row => row.Accepted);
            importSummary.Text = $"{accepted} accepted · {result.Rows.Length - accepted} rejected";
            importRows.ItemsSource = result.Rows.Select(row => new ListBoxItem
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new TextBlock { Text = row.ToString(), TextWrapping = TextWrapping.Wrap },
            }).ToArray();
            importRows.Visibility = Visibility.Visible;
            importReceipt = result.UndoId;
            status.Text = "";
            record("SnippetImportReported");
            if (group is null)
                await LoadPersonal();
            if (closed) return;
            search.Text = "";
            UpdateResults();
        }
        catch (Exception error) when (IsLibraryError(error))
        {
            if (!closed)
                importSummary.Text = error switch
                {
                    InvalidDataException => error.Message,
                    System.Text.Json.JsonException => "Choose a well-formed UTF-8 JSON file.",
                    _ => "TypeOn couldn’t complete the import. Check the collection and try again.",
                };
        }
        finally
        {
            if (!closed)
                SetWorking(false);
        }
        if (!closed && group is not null)
            await RefreshGroups(force: true);
    }

    private async Task UndoImport()
    {
        if (working || !CanEdit || importReceipt is not { } receipt)
            return;
        string? group = GroupId;
        SetWorking(true);
        try
        {
            bool undone = group is not null && account is not null
                ? await library.UndoSharedImport(account, readKey(account), group, receipt, lifetime.Token)
                : await Task.Run(() => library.UndoPersonalImport(account, receipt), lifetime.Token);
            if (closed || GroupId != group)
                return;

            ClearImportReport();
            importSummary.Text = undone ? "Import undone. Existing snippets were kept."
                : "Undo is unavailable because the import or its snippets changed.";
            if (undone)
                record("SnippetImportUndone");
            if (group is null)
                await LoadPersonal();
            if (closed) return;
            UpdateResults();
        }
        catch (Exception error) when (IsLibraryError(error))
        {
            if (!closed)
                importSummary.Text = "TypeOn couldn’t undo the import. Check the collection and try again.";
        }
        finally
        {
            if (!closed)
                SetWorking(false);
        }
        if (!closed && group is not null)
            await RefreshGroups(force: true);
    }
}
