using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TypeOn.Preferences;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    internal sealed record WritingModelDefaults(string? Rewrite = null, string? Translation = null, string? Chat = null);
    private sealed record ModelChoice(string? Id, string Label, bool Available = true);

    private WritingModelDefaults writingModels = new();
    private string writingModelsPath = "";
    private string? catalogClient;
    private int modelRefresh;

    private void InitializeWritingModels(StartupSetting<WritingModelDefaults> setting)
    {
        writingModelsPath = setting.Path;
        writingModels = setting.Value ?? new();
        if (setting.Error is not null)
        {
            WritingModelsStatus.Text = "TypeOn couldn’t read the saved model preferences.";
        }
    }

    private async void ReloadWritingModels(object sender, RoutedEventArgs args) => await RefreshWritingModels(force: true);

    private async Task RefreshWritingModels(bool force = false)
    {
        string? clientId = ChatGptForChat;
        if (clientId is not null && (WritingAssistant.Engine.AiEndpoint.IsCustom(clientId) ||
            chatGpt.Compatible.DefaultChatModel(clientId) is not null))
        {
            ++modelRefresh;
            catalogClient = null;
            SaveWritingModelsButton.IsEnabled = RefreshWritingModelsButton.IsEnabled = false;
            ChatModel.IsEnabled = RewriteModel.IsEnabled = TranslationModel.IsEnabled = false;
            ChatModel.ItemsSource = RewriteModel.ItemsSource = TranslationModel.ItemsSource = null;
            ConnectWritingModelsButton.Visibility = Visibility.Visible;
            var selected = chatGpt.Compatible.Active?.Model ?? chatGpt.Compatible.DefaultChatModel(clientId);
            WritingModelsStatus.Text = $"Using {AiLabel} · {selected}. Change the active model in Connections.";
            return;
        }
        if (!force && clientId is not null && clientId == catalogClient && SaveWritingModelsButton.IsEnabled)
            return;

        int refresh = ++modelRefresh;
        catalogClient = null;
        SaveWritingModelsButton.IsEnabled = ChatModel.IsEnabled = RewriteModel.IsEnabled = TranslationModel.IsEnabled = false;
        RefreshWritingModelsButton.IsEnabled = false;
        ConnectWritingModelsButton.Visibility = clientId is null ? Visibility.Visible : Visibility.Collapsed;
        if (clientId is null)
        {
            ChatModel.ItemsSource = RewriteModel.ItemsSource = TranslationModel.ItemsSource = null;
            WritingModelsStatus.Text = "Connect ChatGPT to see the models available to your account.";
            return;
        }

        WritingModelsStatus.Text = "Loading ChatGPT models…";
        try
        {
            string[] models = await chatGpt.AvailableModels(clientId, preferenceLifetime.Token);
            if (!IsCurrent())
                return;
            catalogClient = clientId;
            SetChoices(ChatModel, models, writingModels.Chat);
            SetChoices(RewriteModel, models, writingModels.Rewrite);
            SetChoices(TranslationModel, models, writingModels.Translation);
            ChatModel.IsEnabled = RewriteModel.IsEnabled = TranslationModel.IsEnabled = SaveWritingModelsButton.IsEnabled = true;
            WritingModelsStatus.Text = models.Length == 0 ? "ChatGPT returned no selectable models for this account." : "";
        }
        catch (OperationCanceledException) when (preferenceLifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsChatGptError(error))
        {
            if (IsCurrent())
                WritingModelsStatus.Text = "TypeOn couldn’t load ChatGPT models. Refresh to try again.";
        }
        finally
        {
            if (IsCurrent())
                RefreshWritingModelsButton.IsEnabled = true;
        }

        bool IsCurrent() => refresh == modelRefresh && ChatGptForChat == clientId && !preferenceLifetime.IsCancellationRequested;
    }

    private static void SetChoices(ComboBox selector, string[] models, string? saved)
    {
        var choices = new List<ModelChoice> { new(null, "Automatic") };
        choices.AddRange(models.Select(model => new ModelChoice(model, model)));
        if (saved is not null && !models.Contains(saved, StringComparer.Ordinal))
            choices.Add(new(saved, $"{saved} (unavailable)", Available: false));
        selector.ItemsSource = choices.Select(choice => new ComboBoxItem { Content = choice.Label, Tag = choice }).ToArray();
        selector.SelectedIndex = choices.FindIndex(choice => choice.Id == saved);
    }

    private void SaveWritingModels(object sender, RoutedEventArgs args)
    {
        if (catalogClient is null || catalogClient != ChatGptForChat ||
            ChatModel.SelectedItem is not ComboBoxItem { Tag: ModelChoice chat } ||
            RewriteModel.SelectedItem is not ComboBoxItem { Tag: ModelChoice rewrite } ||
            TranslationModel.SelectedItem is not ComboBoxItem { Tag: ModelChoice translation })
            return;
        if (!chat.Available || !rewrite.Available || !translation.Available)
        {
            WritingModelsStatus.Text = "Choose an available model or Automatic.";
            return;
        }
        var defaults = new WritingModelDefaults(rewrite.Id, translation.Id, chat.Id);
        try
        {
            PreferenceFiles.Save(writingModelsPath, defaults);
            writingModels = defaults;
            WritingModelsStatus.Text = "Model preferences saved.";
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            WritingModelsStatus.Text = "TypeOn couldn’t save your model preferences.";
        }
    }
}
