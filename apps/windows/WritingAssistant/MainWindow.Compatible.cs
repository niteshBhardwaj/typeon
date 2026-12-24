using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private bool apiReady, apiBusy, apiLoading;
    private AiEndpoint[] apiProfiles = [];
    private AiEndpoint? SelectedApi => ApiProfiles.SelectedIndex is > 1 and var i && i - 2 < apiProfiles.Length
        ? apiProfiles[i - 2] : null;
    private string AiLabel => chatGpt.Compatible.Active?.Label ?? "ChatGPT";

    private async Task LoadAiConnections(CancellationToken token)
    {
        try
        {
            await chatGpt.Compatible.Load(token);
            if (token.IsCancellationRequested) return;
            apiReady = true;
            PopulateApi();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception)
        {
            ApiStatus.Text = "The encrypted API settings could not be read. Personal AI requests are paused.";
        }
        await LoadChatGptAccounts(token);
    }

    private void PopulateApi()
    {
        apiLoading = true;
        apiProfiles = chatGpt.Compatible.Saved;
        ApiProfiles.ItemsSource = new[] { "Add Groq", "Add compatible API" }
            .Concat(apiProfiles.Select((p, i) => $"{i + 1}. {p.Label} · {p.Model}")).ToArray();
        int index = Array.FindIndex(apiProfiles, p => p.Id == chatGpt.Compatible.Active?.Id);
        ApiProfiles.SelectedIndex = index < 0 ? 0 : index + 2;
        apiLoading = false;
        ShowApi();
    }

    private void PickApiProfile(object sender, SelectionChangedEventArgs args)
    {
        if (!apiLoading && apiReady) ShowApi();
    }

    private void ShowApi()
    {
        var profile = SelectedApi;
        bool groq = ApiProfiles.SelectedIndex == 0;
        ApiKey.Password = "";
        ApiStatus.Text = "";
        ApiUrl.Text = profile?.Url ?? (groq ? "https://api.groq.com/openai/v1/chat/completions" : "");
        ApiModel.Text = profile?.Model ?? (groq ? "openai/gpt-oss-120b" : "");
        ApiKey.PlaceholderText = profile is null ? "Paste your key without Bearer" : "Leave blank to keep the saved key";
        UpdateApiControls();
    }

    private void ApiUrlChanged(TextBox sender, TextBoxBeforeTextChangingEventArgs args)
    {
        if (ApiKey is null) return;
        ApiKey.Password = "";
        ApiKey.PlaceholderText = SelectedApi?.Url == args.NewText.Trim()
            ? "Leave blank to keep the saved key" : "Enter the key for this URL";
        ApiStatus.Text = "";
    }

    private void UpdateApiControls()
    {
        UpdateDefaultChoices();
        bool edit = apiReady && !apiBusy;
        var active = chatGpt.Compatible.Active;
        ApiActive.Text = !ChatGptAllowed ? "Personal AI is restricted by your organization." :
            active is null ? "No custom API in use." : $"Active · {active.Host} · {active.Model}";
        ApiProfiles.IsEnabled = edit;
        ApiSave.IsEnabled = ApiTest.IsEnabled = ApiUrl.IsEnabled = ApiModel.IsEnabled =
            ApiKey.IsEnabled = edit && ChatGptAllowed && !chatGptBusy;
        ApiAddModel.Visibility = SelectedApi is null ? Visibility.Collapsed : Visibility.Visible;
        ApiAddModel.IsEnabled = ApiSave.IsEnabled;
        ApiRemove.IsEnabled = edit && SelectedApi is not null;
        ApiDisable.IsEnabled = edit && active is not null;
    }

    private async void ChangeApi(object sender, RoutedEventArgs args)
    {
        if (!apiReady || apiBusy || sender is not Button action) return;
        var store = chatGpt.Compatible;
        var id = SelectedApi?.Id;
        var url = ApiUrl.Text.Trim();
        var model = ApiModel.Text.Trim();
        var token = preferenceLifetime.Token;
        apiBusy = true;
        UpdateApiControls();
        try
        {
            if (action == ApiDisable) await store.Disable(token);
            else if (action == ApiRemove && id is not null) await store.Remove(id, token);
            else
            {
                if (!ChatGptAllowed || chatGptBusy) return;
                if (action == ApiTest)
                {
                    ApiStatus.Text = "Testing the selected endpoint…";
                    using var run = CancellationTokenSource.CreateLinkedTokenSource(token, GetInferencePolicy().Revoked);
                    var failure = await store.Test(id, url, model, ApiKey.Password.Trim(), run.Token);
                    ApiStatus.Text = failure is null ? "Connection worked. Choose Save and use to activate it." :
                        failure == "invalid_response" ? "Expected a complete Chat Completions text response." : RewriteWindow.Explain(failure);
                    return;
                }
                if (action == ApiAddModel)
                    await store.AddModel(id!, url, model, ApiKey.Password.Trim(), token);
                else
                    await store.SaveAndUse(id, url, model, ApiKey.Password.Trim(), token);
            }
            if (token.IsCancellationRequested) return;
            PopulateApi();
            DefaultAiStatus.Text = "";
            InvalidateInference();
            if (PreferencesPage.Visibility == Visibility.Visible) _ = RefreshWritingModels();
            ApiStatus.Text = action == ApiAddModel ? "Model added. Your default is unchanged." : action == ApiRemove ? "Connection removed." : action == ApiDisable
                ? "Custom API disabled." : $"Now using {AiLabel} for personal AI requests.";
        }
        catch (OperationCanceledException) { ApiStatus.Text = "Connection change cancelled."; }
        catch (ArgumentException error) { ApiStatus.Text = error.Message; }
        catch (Exception) { ApiStatus.Text = "Could not update the connection. Check your settings and try again."; }
        finally { apiBusy = false; UpdateApiControls(); }
    }
}
