using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private SelectionTab[] selectionTabs = [.. SelectionTabs.Default];
    private string selectionTabsPath = "";
    private bool rebuildingSelectionTabList;

    private void InitializeSelectionTabs(string directory)
    {
        selectionTabsPath = Path.Combine(directory, "selection-tabs.json");
        try { selectionTabs = SelectionTabs.Load(selectionTabsPath); }
        catch (Exception error) when (IsPreferenceError(error))
        {
            SelectionTabStatus.Text = "TypeOn couldn’t load your selection tabs. Default tabs are shown.";
        }
        RefreshSelectionTabList(0);
    }

    private void RefreshSelectionTabList(int selectedIndex)
    {
        rebuildingSelectionTabList = true;
        try
        {
            SelectionTabList.ItemsSource = selectionTabs.Select(tab => tab.Name).ToArray();
            SelectionTabList.SelectedIndex = selectedIndex;
        }
        finally { rebuildingSelectionTabList = false; }
        ShowSelectionTabEditor();
        if (SelectionTabList.SelectedItem is { } selected)
            SelectionTabList.ScrollIntoView(selected);
    }

    private void SelectionTabChanged(object sender, SelectionChangedEventArgs args)
    {
        if (rebuildingSelectionTabList)
            return;
        SelectionTabStatus.Text = "";
        ShowSelectionTabEditor();
    }

    private void ShowSelectionTabEditor()
    {
        int index = SelectionTabList.SelectedIndex;
        var tab = index < 0 ? null : selectionTabs[index];
        bool editable = tab is null or { Action: SelectionAction.Custom };
        MoveSelectionTabUp.IsEnabled = index > 0;
        MoveSelectionTabDown.IsEnabled = index >= 0 && index < selectionTabs.Length - 1;
        SelectionTabName.IsReadOnly = SelectionTabPrompt.IsReadOnly = !editable;
        SelectionTabName.MaxLength = SelectionTabs.NameLimit;
        SelectionTabPrompt.MaxLength = editable ? ParagraphRewrite.CustomLimit : 0;
        SelectionTabName.Text = tab?.Name ?? "";
        SelectionTabPrompt.Text = tab is null ? "" : editable ? tab.Prompt! : SelectionTabs.PromptFor(tab.Action).TrimEnd();
        SelectionTabPromptHint.Text = editable ? "Custom tabs use your connected ChatGPT account." :
            tab?.Action == SelectionAction.Tone ? "Diplomatic uses the local rewrite when one is available." : "";
        SelectionTabPromptHint.Visibility = SelectionTabPromptHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SelectionTabEditButtons.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        RemoveSelectionTabButton.Visibility = tab is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddSelectionTab(object sender, RoutedEventArgs args)
    {
        SelectionTabList.SelectedIndex = -1;
        SelectionTabStatus.Text = "";
        ShowSelectionTabEditor();
        SelectionTabName.Focus(FocusState.Programmatic);
    }

    private void SaveSelectionTab(object sender, RoutedEventArgs args)
    {
        int index = SelectionTabList.SelectedIndex;
        if (index >= 0 && selectionTabs[index].Action != SelectionAction.Custom)
            return;
        string name = SelectionTabName.Text.Trim();
        string prompt = SelectionTabPrompt.Text.Trim();
        var others = selectionTabs.Where((_, position) => position != index);
        if (SelectionTabs.ValidateCustom(name, prompt, others) is { } error)
        {
            SelectionTabStatus.Text = error;
            return;
        }
        var tabs = selectionTabs.ToList();
        if (index < 0)
        {
            index = tabs.Count;
            tabs.Add(new(SelectionAction.Custom, name, prompt));
        }
        else
            tabs[index] = new(SelectionAction.Custom, name, prompt);
        SaveSelectionTabs([.. tabs], index, "Tab saved.");
    }

    private void RemoveSelectionTab(object sender, RoutedEventArgs args)
    {
        int index = SelectionTabList.SelectedIndex;
        if (index < 0 || selectionTabs[index].Action != SelectionAction.Custom)
            return;
        var tabs = selectionTabs.ToList();
        tabs.RemoveAt(index);
        SaveSelectionTabs([.. tabs], Math.Min(index, tabs.Count - 1), "Tab removed.");
    }

    private void MoveSelectionTabEarlier(object sender, RoutedEventArgs args) => MoveSelectionTab(-1);
    private void MoveSelectionTabLater(object sender, RoutedEventArgs args) => MoveSelectionTab(1);

    private void MoveSelectionTab(int offset)
    {
        int index = SelectionTabList.SelectedIndex;
        int next = index + offset;
        if (index < 0 || next < 0 || next >= selectionTabs.Length)
            return;
        var tabs = (SelectionTab[])selectionTabs.Clone();
        (tabs[index], tabs[next]) = (tabs[next], tabs[index]);
        SaveSelectionTabs(tabs, next, "Tab order saved.");
    }

    private void SaveSelectionTabs(SelectionTab[] tabs, int selectedIndex, string message)
    {
        try { SelectionTabs.Save(selectionTabsPath, tabs); }
        catch (Exception error) when (IsPreferenceError(error))
        {
            SelectionTabStatus.Text = "TypeOn couldn’t save your selection tabs.";
            return;
        }
        selectionTabs = tabs;
        selectionTools?.SetTabs(tabs);
        RefreshSelectionTabList(selectedIndex);
        SelectionTabStatus.Text = message;
    }
}
