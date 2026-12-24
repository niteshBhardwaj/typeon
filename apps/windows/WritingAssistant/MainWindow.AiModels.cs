using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed record AiChoice(string Id, string Label, string? Model, AiEndpoint? Endpoint);

public sealed partial class MainWindow
{
    private AiChoice[] defaultChoices = [];
    private (string? Id, string? Model) displayedDefault;
    private string? PlanId => activeChatGpt is { CanUsePlan: true } account ? account.Id : null;

    private AiChoice[] AiChoices(bool defaultFirst = true)
    {
        if (!ChatGptAllowed || !apiReady) return [];
        var choices = new List<AiChoice>();
        var store = chatGpt.Compatible;
        if (PlanId is { } id)
        {
            choices.Add(new(id, "ChatGPT · Use task preferences", null, null));
            var models = chatGpt.KnownModels(id).AsEnumerable();
            if (store.DefaultChatModel(id) is { } saved) models = models.Append(saved);
            foreach (var model in models.Distinct(StringComparer.Ordinal))
                choices.Add(new(id, $"ChatGPT · {model}", model, null));
        }
        foreach (var endpoint in store.Saved)
            choices.Add(new(endpoint.Id, $"{endpoint.Label} · {endpoint.Model}", endpoint.Model, endpoint));
        if (!defaultFirst) return choices.ToArray();
        return choices.OrderByDescending(c => c.Id == ChatGptForChat &&
            (c.Endpoint is not null || c.Model == store.DefaultChatModel(c.Id))).ToArray();
    }

    private bool CanUseChoice(AiChoice choice) => ChatGptForCorrection is not null &&
        (choice.Endpoint is null ? PlanId == choice.Id : chatGpt.Compatible.Saved.Any(e => ReferenceEquals(e, choice.Endpoint)));

    private void UpdateDefaultChoices(bool force = false)
    {
        if (DefaultAiCard is null) return;
        var choices = AiChoices(false);
        DefaultAiCard.Visibility = choices.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LoadAiModels.Visibility = PlanId is null ? Visibility.Collapsed : Visibility.Visible;
        LoadAiModels.IsEnabled = !apiBusy && !chatGptBusy;
        foreach (var item in DefaultAiList.Children.OfType<RadioButton>()) item.IsEnabled = LoadAiModels.IsEnabled;
        string? current = ChatGptForChat;
        var selected = (current, current is null ? null : chatGpt.Compatible.DefaultChatModel(current));
        if (!force && displayedDefault == selected && defaultChoices.SequenceEqual(choices)) return;
        displayedDefault = selected;
        defaultChoices = choices;
        DefaultAiList.Children.Clear();
        foreach (var choice in choices)
        {
            var radio = new RadioButton
            {
                Content = new TextBlock { Text = choice.Label, TextWrapping = TextWrapping.Wrap },
                Tag = choice, GroupName = "DefaultPersonalModel",
                IsEnabled = LoadAiModels.IsEnabled,
                IsChecked = choice.Id == current && (choice.Endpoint is not null || choice.Model == selected.Item2)
            };
            AutomationProperties.SetName(radio, choice.Label);
            AutomationProperties.SetAutomationId(radio, $"DefaultAi{DefaultAiList.Children.Count}");
            radio.Checked += ChooseDefault;
            DefaultAiList.Children.Add(radio);
        }
    }

    private async void ChooseDefault(object sender, RoutedEventArgs args)
    {
        if (sender is not RadioButton { Tag: AiChoice choice } || apiBusy || chatGptBusy || !ChatGptAllowed) return;
        apiBusy = true;
        UpdateApiControls();
        try
        {
            await chatGpt.Compatible.SetDefault(choice.Endpoint?.Id, choice.Endpoint is null ? choice.Id : null,
                choice.Endpoint is null ? choice.Model : null, preferenceLifetime.Token);
            InvalidateInference();
            DefaultAiStatus.Text = $"Default saved · {choice.Label}";
        }
        catch (OperationCanceledException) { }
        catch (Exception) { DefaultAiStatus.Text = "Could not save the default model."; }
        finally
        {
            apiBusy = false;
            UpdateApiControls();
            UpdateDefaultChoices(true);
            DefaultAiList.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Focus(FocusState.Keyboard);
        }
    }

    private async void ListAiModels(object sender, RoutedEventArgs args)
    {
        if (PlanId is not { } id || !ChatGptAllowed || apiBusy) return;
        apiBusy = true;
        UpdateApiControls();
        DefaultAiStatus.Text = "Loading ChatGPT models…";
        try
        {
            var models = await chatGpt.AvailableModels(id, preferenceLifetime.Token);
            DefaultAiStatus.Text = models.Length == 0 ? "No models were returned." : "";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsChatGptError(error)) { DefaultAiStatus.Text = "Could not load ChatGPT models."; }
        finally { apiBusy = false; UpdateApiControls(); }
    }
}
