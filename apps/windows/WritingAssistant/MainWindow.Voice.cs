using Microsoft.UI.Xaml;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly VoiceClient voiceClient = new();
    private PersonalVoiceWindow? voiceWindow;

    private void OpenPersonalVoice(object sender, RoutedEventArgs args)
    {
        if (!AllowsFeature(ManagedFeature.Ai | ManagedFeature.Rewrite))
            return;
        if (voiceWindow is { } existing)
        {
            PresentTool(existing);
            return;
        }
        var window = profiles?.Active is { } account
            ? new PersonalVoiceWindow(
                token => voiceClient.Read(account, ReadKey(account), token),
                (update, token) => voiceClient.Save(account, ReadKey(account), update, token),
                (revision, token) => voiceClient.Delete(account, ReadKey(account), revision, token))
            : new PersonalVoiceWindow();
        voiceWindow = window;
        window.Closed += (_, _) => voiceWindow = null;
        PresentTool(window);
    }
}
