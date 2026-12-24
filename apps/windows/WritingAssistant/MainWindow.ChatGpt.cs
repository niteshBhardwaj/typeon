using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TypeOn.Inference;
using TypeOn.Preferences;
using Windows.ApplicationModel.DataTransfer;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly ChatGptConnection chatGpt;
    private ChatGptAccount[] chatGptAccounts = [];
    private ChatGptAccount? activeChatGpt;
    private CancellationTokenSource? chatGptSignIn;
    private Uri? chatGptSignInLink;
    private bool chatGptBusy;
    private bool chatGptLoaded;

    private bool ChatGptAllowed => Volatile.Read(ref workAccess).AllowsPersonalInference && AllowsFeature(ManagedFeature.Ai);

    private string? ChatGptForChat => !ChatGptAllowed || !apiReady ? null :
        chatGpt.Compatible.Active?.Id ?? (activeChatGpt is { CanUsePlan: true } account ? account.Id : null);

    private string? ChatGptForCorrection => !chatGptBusy && AllowsFeature(ManagedFeature.Rewrite) ? ChatGptForChat : null;

    private Func<InferenceRequest, CancellationToken, Task<InferenceAttempt>> ChatGptSender(string clientId, bool preferLuna = false, Action<string>? onDelta = null, AiChoice? choice = null)
    {
        var policy = ChatGptCorrectionPolicy(clientId, choice);
        string? model = choice is null ? chatGpt.Compatible.DefaultChatModel(clientId) : choice.Model;
        var models = writingModels;
        return (request, token) => chatGpt.Preview(clientId, request, policy, token, preferLuna, model ?? request.Operation switch
        {
            "rewrite" or "correct" or "draft" => models.Rewrite,
            "translate" => models.Translation,
            "chat" => models.Chat,
            _ => null,
        }, onDelta);
    }

    private InferenceContentPolicy ChatGptCorrectionPolicy(string clientId, AiChoice? choice = null)
    {
        var policy = GetInferencePolicy();
        return policy with { PopupEndpoint = choice?.Endpoint,
            IsCurrent = () => policy.IsCurrent() && (choice is null ? ChatGptForCorrection == clientId : CanUseChoice(choice)) };
    }

    private void PrepareChatGptWriting(string clientId)
    {
        if (AiEndpoint.IsCustom(clientId)) return;
        var token = preferenceLifetime.Token;
        _ = Task.Run(() => chatGpt.PrepareLunaModel(clientId, token), token);
    }

    private ChatGptAccount? SelectedChatGpt => ChatGptAccounts.SelectedIndex is >= 0 and var index && index < chatGptAccounts.Length
        ? chatGptAccounts[index] : null;

    private async Task LoadChatGptAccounts(CancellationToken token)
    {
        try
        {
            var result = await chatGpt.Accounts(token);
            if (token.IsCancellationRequested) return;
            activeChatGpt = result.Accounts.FirstOrDefault(item => item.Id == result.Active);
            chatGptAccounts = result.Accounts;
            ChatGptAccounts.ItemsSource = result.Accounts.Select((item, index) =>
                $"{item.Email ?? "ChatGPT account"} · Connection {index + 1}").ToArray();
            int activeIndex = Array.FindIndex(result.Accounts, item => item.Id == result.Active);
            ChatGptAccounts.SelectedIndex = activeIndex >= 0 ? activeIndex : result.Accounts.Length == 0 ? -1 : 0;
            chatGptLoaded = true;
            SetChatGptStatus(activeChatGpt switch
            {
                { CanUsePlan: true } account => $"ChatGPT plan connected · {account.Email ?? "Connected"}",
                { SignedIn: true } => "Connected. Authorize ChatGPT plan usage for chat and corrections.",
                _ => "Connect your ChatGPT account to use your plan.",
            });
            UpdateInferenceControls();
            if (PreferencesPage.Visibility == Visibility.Visible)
                _ = RefreshWritingModels();
            if (ChatGptForChat is { } clientId && AllowsFeature(ManagedFeature.Rewrite))
                PrepareChatGptWriting(clientId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsChatGptError(error))
        {
            chatGptLoaded = false;
            activeChatGpt = null;
            SetChatGptStatus("TypeOn couldn’t read the saved ChatGPT connection.");
            UpdateInferenceControls();
        }
    }

    private void UpdateChatGptControls()
    {
        if (!chatGptBusy && pausedPlan is not null && pausedPlan != ChatGptForCorrection) ClearPausedWriter();
        if (chatWindow is { } window && window.PlanAccountId != ChatGptForChat)
            CloseChat();
        if (guidedWriting is { PlanAccountId: { } planId } tool && (chatGptBusy || planId != ChatGptForChat))
            tool.Close();
        if (draftWindow?.PlanAccountId is { } writerId && (chatGptBusy || writerId != ChatGptForCorrection))
            draftWindow.Close();
        UpdateApiControls();
        bool saved = chatGptAccounts.Length > 0;
        ChatGptAccounts.Visibility = AddChatGpt.Visibility = saved ? Visibility.Visible : Visibility.Collapsed;
        ChatGptAccounts.IsEnabled = !chatGptBusy;
        ConnectChatGpt.IsEnabled = AddChatGpt.IsEnabled = chatGptLoaded && ChatGptAllowed && !chatGptBusy;
        DisconnectChatGpt.Visibility = SelectedChatGpt is { SignedIn: true } ? Visibility.Visible : Visibility.Collapsed;
        DisconnectChatGpt.IsEnabled = !chatGptBusy;
        CancelChatGpt.Visibility = chatGptSignIn is null ? Visibility.Collapsed : Visibility.Visible;
        ManageChatGptUsage.Visibility = activeChatGpt is { CanUsePlan: true } ? Visibility.Visible : Visibility.Collapsed;
        bool connected = activeChatGpt is { CanUsePlan: true };
        FirstUseChatGptButton.Content = connected ? "Manage connection" : "Continue with ChatGPT";
        FirstUseChatGptButton.IsEnabled = chatGptLoaded && !chatGptBusy && (connected || ChatGptAllowed);
        FirstUseCancelChatGpt.Visibility = CancelChatGpt.Visibility;
        CopyChatGptLink.Visibility = FirstUseCopyChatGptLink.Visibility = ChatGptAllowed && chatGptSignInLink is not null
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetChatGptStatus(string status)
    {
        ChatGptStatus.Text = status;
        // The welcome page shows connection state without repeating the account address.
        FirstUseChatGptStatus.Text = status.StartsWith("ChatGPT plan connected", StringComparison.Ordinal)
            ? "ChatGPT is connected." : status;
        FirstUseChatGptStatus.Visibility = Visibility.Visible;
    }

    private void ChatGptAccountChanged(object sender, SelectionChangedEventArgs args) => UpdateChatGptControls();

    private async void ConnectFirstUseChatGpt(object sender, RoutedEventArgs args)
    {
        if (activeChatGpt is { CanUsePlan: true })
            ShowDesktopPage(LauncherDestination.Connections);
        else
            await StartChatGptSignIn(activeChatGpt?.Id);
    }

    private async void SignInChatGpt(object sender, RoutedEventArgs args) =>
        await StartChatGptSignIn(ReferenceEquals(sender, AddChatGpt) ? null : SelectedChatGpt?.Id);

    private async Task StartChatGptSignIn(string? clientId)
    {
        if (!ChatGptAllowed || chatGptBusy) return;
        using var signIn = CancellationTokenSource.CreateLinkedTokenSource(preferenceLifetime.Token);
        var dispatcher = DispatcherQueue;
        chatGptSignIn = signIn;
        chatGptBusy = true;
        InvalidateInference();
        rewriteWindow?.Close();
        if (chatWindow?.PlanAccountId is not null) CloseChat();
        SetChatGptStatus("Preparing ChatGPT sign-in…");
        try
        {
            bool firstUse = await chatGpt.SignIn(clientId,
                uri => dispatcher.TryEnqueue(() => OfferChatGptSignIn(uri, signIn)), signIn.Token);
            chatGptSignInLink = null;
            UpdateChatGptControls();
            await LoadChatGptAccounts(preferenceLifetime.Token);
            if (firstUse && !signIn.IsCancellationRequested && WorkspaceRoot.XamlRoot is not null)
            {
                await WorkspaceLayout.ThemeDialog(WorkspaceRoot, new ContentDialog
                {
                    Title = "You’re using your ChatGPT plan",
                    Content = "Chat and eligible corrections use your plan allowance. You can review usage in ChatGPT settings.",
                    CloseButtonText = "Got it",
                }).ShowAsync();
            }
        }
        catch (OperationCanceledException)
        {
            SetChatGptStatus(signIn.IsCancellationRequested ? "ChatGPT sign-in cancelled." : "ChatGPT sign-in timed out. Try again.");
        }
        catch (Exception error) when (IsChatGptError(error))
        {
            SetChatGptStatus(error is ChatGptException { Message: "chatgpt_denied" } ? "ChatGPT authorization was declined." :
                "TypeOn couldn’t complete ChatGPT sign-in. Try again.");
        }
        finally
        {
            chatGptSignInLink = null;
            chatGptSignIn = null;
            chatGptBusy = false;
            UpdateInferenceControls();
        }
    }

    private async void OfferChatGptSignIn(Uri uri, CancellationTokenSource attempt)
    {
        if (!IsCurrentChatGptSignIn(attempt)) return;
        chatGptSignInLink = uri;
        UpdateChatGptControls();
        SetChatGptStatus("Complete sign-in in your browser. If it doesn’t open, copy the sign-in link and paste it into your browser.");
        try
        {
            if (await ChatGptBrowser.Open(uri, WritingSurfaceHandle) is { } launchMethod)
            {
                trace?.Policy("ChatGptSignInBrowserRequested", launchMethod);
                return;
            }
            trace?.Policy("ChatGptSignInBrowserUnavailable", "Windows launcher declined");
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            trace?.Policy("ChatGptSignInBrowserUnavailable", error.GetType().Name);
        }
        if (IsCurrentChatGptSignIn(attempt))
            SetChatGptStatus("TypeOn couldn’t open your browser. Copy the sign-in link and paste it into your browser.");
    }

    private bool IsCurrentChatGptSignIn(CancellationTokenSource attempt) =>
        ReferenceEquals(chatGptSignIn, attempt) && !attempt.IsCancellationRequested && ChatGptAllowed;

    private void CopyChatGptSignInLink(object sender, RoutedEventArgs args)
    {
        if (!ChatGptAllowed || chatGptSignInLink is not { } link) return;
        try
        {
            var data = new DataPackage();
            data.SetText(link.AbsoluteUri);
            if (Clipboard.SetContentWithOptions(data, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false }))
            {
                trace?.Policy("ChatGptSignInLinkCopied", "authorization");
                SetChatGptStatus("Sign-in link copied. Paste it into your browser, then return here.");
                return;
            }
        }
        catch (COMException) { }
        SetChatGptStatus("TypeOn couldn’t copy the sign-in link. Try copying it again.");
    }

    private void CancelChatGptSignIn(object sender, RoutedEventArgs args)
    {
        chatGptSignInLink = null;
        UpdateChatGptControls();
        chatGptSignIn?.Cancel();
    }

    private async void SignOutChatGpt(object sender, RoutedEventArgs args)
    {
        if (chatGptBusy || SelectedChatGpt is not { SignedIn: true } account) return;
        chatGptBusy = true;
        InvalidateInference();
        rewriteWindow?.Close();
        if (chatWindow?.PlanAccountId is not null) CloseChat();
        try
        {
            bool revoked = await chatGpt.SignOut(account.Id, preferenceLifetime.Token);
            await LoadChatGptAccounts(preferenceLifetime.Token);
            if (!revoked)
                SetChatGptStatus("Signed out on this device. Open ChatGPT settings to disconnect TypeOn there.");
        }
        catch (OperationCanceledException) when (preferenceLifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsChatGptError(error))
        {
            SetChatGptStatus("TypeOn couldn’t finish signing out of this connection.");
        }
        finally
        {
            chatGptBusy = false;
            UpdateInferenceControls();
        }
    }

    private static bool IsChatGptError(Exception error) => IsPreferenceError(error) || error is ChatGptException or
        HttpRequestException or System.Net.Sockets.SocketException or Win32Exception or InvalidOperationException;
}
