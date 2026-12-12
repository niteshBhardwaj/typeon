using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml;
using TypeOn.Preferences;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private ChatWindow? chatWindow;
    private FocusedTarget? chatSource;

    private void OpenChatButton(object sender, RoutedEventArgs args) => OpenChat();

    private void CloseChat()
    {
        if (chatWindow is not { } window)
            return;
        bool wasVisible = ChatPageHost.Visibility == Visibility.Visible;
        chatWindow = null;
        chatSource = null;
        ChatPageHost.Content = null;
        ChatPageHost.Visibility = Visibility.Collapsed;
        window.Dispose();
        if (wasVisible && launcherReview is not { HasLauncherPopup: true, Destination: LauncherDestination.Chat })
            ReturnToWritingTools();
    }

    private void OpenChatAtFocus()
    {
        if (currentTarget is { } target && (currentParagraph ?? previousSnippetParagraph) is { } snapshot)
            OpenChat(snapshot, target);
        else
            OpenChat();
    }

    private void OpenChat(FocusedParagraph? snapshot = null, FocusedTarget? target = null)
    {
        if (!AllowsFeature(ManagedFeature.Ai))
            return;
        if (chatWindow is not { } window)
        {
            chatSource = null;
            var prefs = writingSnapshot.Preferences;
            string locale = prefs.LanguageMode is "auto" or "en" ? prefs.Locale : prefs.LanguageMode;
            ChatWindow.Plan? plan = CreateChatPlan();
            window = new ChatWindow(inference, plan is null ? profiles?.Active : null, ReadKey, locale,
                () => AllowsFeature(ManagedFeature.Ai) && chatSource is { } source && CanInspectTarget(source),
                kind => trace?.Policy(kind), plan, () => tray?.ActiveShortcut(ShortcutAction.ChatWithSelection)?.ToString(), () =>
                {
                    ShowDesktopPage(ConnectionsDestination);
                    SyncLauncherPage(ConnectionsDestination);
                    ActivateWritingSurface();
                }, ReturnToWritingTools);
            window.SetTheme(DarkAppearance);
            chatWindow = window;
            ChatPageHost.Content = window;
            trace?.Policy("ChatOpened");
        }
        if (window.CanOffer && snapshot is not null && target is { } active && snapshot.Field == active.Field &&
            CanInspectTarget(active))
        {
            // A deliberate shortcut or review-card action selects a source. Normal focus events never change it.
            RewriteSelection? selection = null;
            focusMonitor.UseCurrentRevision(snapshot.Revision, () =>
                selection = RewriteSelection.CaptureWritingSelection(snapshot) ??
                    RewriteSelection.Capture(snapshot, allowCopyOnly: true));
            selection ??= RewriteSelection.Capture(snapshot, allowCopyOnly: false);
            if (selection is { } captured)
            {
                var title = new StringBuilder(241);
                GetWindowText(active.Field.Window.Handle, title, title.Capacity);
                if (NativeEditHost.IsActive(snapshot))
                {
                    string? text = ShareableChatPassage(captured);
                    if (text is { Length: <= DesktopChat.PassageLimit } && !string.IsNullOrWhiteSpace(text))
                    {
                        chatSource = active;
                        window.Offer(new(title.Length > 0 ? title.ToString() : active.Executable, text, (ulong)snapshot.Revision));
                    }
                }
            }
        }
        if (!navigatingLauncher && activeLauncherPopup is null && OpenLauncherHome(LauncherDestination.Chat))
            return;
        if (launcherReview is { HasLauncherPopup: true } popup && !navigatingLauncher)
            popup.SelectLauncherPage(LauncherDestination.Chat, focus: false);
        window.RefreshPassageHint();
        ShowChatPage();
        if (!navigatingLauncher)
            ActivateWritingSurface();
    }

    private ChatWindow.Plan? CreateChatPlan() => ChatGptForChat is { } clientId ? new(clientId, (request, token) =>
    {
        var policy = GetInferencePolicy();
        return chatGpt.Preview(clientId, request, policy with
        { IsCurrent = () => policy.IsCurrent() && !chatGptBusy && ChatGptForChat == clientId }, token,
            preferredModel: writingModels.Chat);
    }) : null;

    private string? ShareableChatPassage(RewriteSelection source)
    {
        var mask = Volatile.Read(ref workAccess).Redact;
        string text = source.Snapshot.Text;
        var start = source.Start;
        var end = source.End;
        if (start == end)
        {
            // Copy-only selections give us the text without a range in the captured paragraph.
            string selected = source.Passage;
            if (mask == SensitiveData.None) return selected;
            start = text.IndexOf(selected, StringComparison.Ordinal);
            if (start < 0 || text.LastIndexOf(selected, StringComparison.Ordinal) != start) return null;
            end = start + selected.Length;
        }
        return ContentRedaction.Apply(text, mask).Text[start..end];
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowText(nint window, StringBuilder text, int capacity);
}
