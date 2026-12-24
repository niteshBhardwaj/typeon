using Microsoft.UI.Xaml;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private GuidedWritingWindow? guidedWriting;

    private void OpenRubricFeedback(object sender, RoutedEventArgs args) => OpenGuidedWriting(GuidedWritingRecipe.Rubric);
    private void OpenCoverLetter(object sender, RoutedEventArgs args) => OpenGuidedWriting(GuidedWritingRecipe.CoverLetter);

    private void OpenGuidedWriting(GuidedWritingRecipe recipe)
    {
        if (!AllowsFeature(ManagedFeature.Ai))
        {
            GuidedWritingStatus.Text = "Online writing tools are unavailable under the current policy.";
            return;
        }

        string? planId = ChatGptForChat;
        var account = profiles?.Active;
        if (planId is not null && chatGptBusy)
        {
            GuidedWritingStatus.Text = "Finish updating your ChatGPT connection and try again.";
            return;
        }
        if (planId is null && account is null)
        {
            GuidedWritingStatus.Text = ChatGptAllowed
                ? "Open Connections to connect ChatGPT or a TypeOn writing service account."
                : "Connect a TypeOn account with writing service access to use this tool.";
            return;
        }

        GuidedWritingStatus.Text = "";
        var policy = GetInferencePolicy();
        int generation = accountGeneration;
        string language = writingSnapshot.Preferences.LanguageMode;
        string locale = language is "auto" or "en" ? writingSnapshot.Preferences.Locale : language;
        bool Current() => accountGeneration == generation && policy.IsCurrent() &&
            (planId is null ? profiles?.Active == account : !chatGptBusy && ChatGptForChat == planId);
        guidedWriting?.Close();
        var window = new GuidedWritingWindow(recipe, planId, Current, async (text, instruction, token) =>
        {
            using var run = CancellationTokenSource.CreateLinkedTokenSource(token, policy.Revoked);
            if (!Current())
                return new(null, "policy_changed");
            if (ContentRedaction.Apply(text, policy.Redact).Ranges.Length > 0 ||
                ContentRedaction.Apply(instruction, policy.Redact).Ranges.Length > 0)
                return new(null, "sensitive_passage");

            var chat = new DesktopChat();
            chat.Attach(new(recipe.Source, text, 0));
            if (planId is not null)
            {
                var planPolicy = policy with { IsCurrent = Current };
                return await chat.Send((request, cancellation) =>
                    chatGpt.Preview(planId, request, planPolicy, cancellation, preferredModel: chatGpt.Compatible.DefaultChatModel(planId) ?? writingModels.Chat),
                    locale, instruction, run.Token);
            }

            if (account is null)
                return new(null, "policy_changed");
            string key = ReadKey(account);
            var access = await inference.ChatAccess(account, key, run.Token);
            if (!Current())
                return new(null, "policy_changed");
            if (access?.ChatAttachments != true)
                return new(null, "chat_attachment_not_allowed");
            return await chat.Send(inference, account, key, locale, instruction, run.Token);
        });
        guidedWriting = window;
        window.Closed += (_, _) =>
        {
            if (guidedWriting == window)
                guidedWriting = null;
        };
        PresentTool(window);
    }
}
