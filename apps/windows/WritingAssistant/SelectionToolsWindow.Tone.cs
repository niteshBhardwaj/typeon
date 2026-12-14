using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private readonly StackPanel tonePanel = new() { Spacing = 8 };
    private readonly TextBlock toneSummary = WorkspaceLayout.Note("");
    private readonly Dictionary<TonePreset, Button> toneChoices = [];
    private readonly Dictionary<ToneEmoji, BitmapImage> toneArtwork = [];
    private TonePreset? selectedTone;
    private bool toneEnabled;
    private bool toneRequested;
    private CancellationTokenSource? toneCheck;

    private Button ToneButton => actionButtons[SelectionAction.Tone];
    private enum ToneEmoji { Speech, Urgent, Appreciative, Friendly, Professional, Direct, Neutral }

    private void InitializeToneControls()
    {
        var tones = new ActionRow();
        tonePanel.Children.Add(toneSummary);
        tonePanel.Children.Add(tones);
        foreach (TonePreset preset in Enum.GetValues<TonePreset>())
        {
            var option = MakeButton(preset.ToString(), async () =>
            {
                if (context is null || selectedAction != SelectionAction.Tone || applying)
                    return;
                if (selectedTone == preset && (request is not null || replacement is not null || positive))
                    return;
                selectedTone = preset;
                await GeneratePreview();
            });
            toneChoices.Add(preset, option);
            tones.Children.Add(option);
        }
    }

    private void InitializeToneFeedback(bool enabled)
    {
        toneEnabled = enabled;
        ShowToneFeedback(null, "", enabled ? "Detecting tone…" : "Tone detection is off.");
    }

    private void StartToneFeedback()
    {
        if (toneRequested || !toneEnabled || anchor is not { } selection)
            return;
        toneRequested = true;
        _ = DetectTone(selection, context?.Source);
    }

    private async Task DetectTone(WritingSelectionAnchor selection, RewriteSelection? source)
    {
        using var run = new CancellationTokenSource();
        toneCheck = run;
        try
        {
            var analysis = await analyzeTone(selection, source, run.Token);
            if (run.IsCancellationRequested || IsDisposed || anchor is not { } live || live.Field != selection.Field ||
                live.Revision != selection.Revision && (source is null || !ReferenceEquals(context?.Source, source)))
                return;

            if (analysis?.Findings is not { Length: > 0 } findings)
            {
                ShowToneFeedback(null, "", "No clear tone detected.");
                return;
            }
            var emoji = findings.Any(finding => finding.Label == "Urgent") ? ToneEmoji.Urgent :
                findings.Any(finding => finding.Label == "Appreciative") ? ToneEmoji.Appreciative :
                findings.Any(finding => finding.Label == "Friendly") ? ToneEmoji.Friendly :
                findings.Any(finding => finding.Label == "Professional") ? ToneEmoji.Professional :
                findings.Any(finding => finding.Label == "Direct") ? ToneEmoji.Direct : ToneEmoji.Neutral;
            ShowToneFeedback(emoji, "Detected tone · " + string.Join(" · ", findings.Select(finding => finding.Label)),
                string.Join(Environment.NewLine, findings.Select(finding => $"{finding.Label} · {finding.Explanation}")));
            trace?.Invoke("SelectionToneDetected", live);
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(toneCheck, run))
                toneCheck = null;
        }
    }

    private void StopToneFeedback()
    {
        toneRequested = false;
        var pending = toneCheck;
        toneCheck = null;
        pending?.Cancel();
    }

    private void ShowToneFeedback(ToneEmoji? emoji, string label, string details)
    {
        var art = LoadToneArtwork(emoji ?? ToneEmoji.Speech);
        launcher.Content = emoji is null || art is null ? new FontIcon { Glyph = "\uE70D", FontSize = 12 } :
            new Image { Source = art, Width = 18, Height = 18 };
        AutomationProperties.SetHelpText(launcher, label);
        var caption = new StackPanel { Spacing = 5, Orientation = Orientation.Horizontal };
        if (art is not null) caption.Children.Add(new Image { Source = art, Width = 17, Height = 17 });
        caption.Children.Add(new TextBlock { Text = "Tone" });
        ToneButton.Content = caption;
        AutomationProperties.SetHelpText(ToneButton, details);
        ToolTipService.SetToolTip(ToneButton, new TextBlock { Text = details, MaxWidth = 280, TextWrapping = TextWrapping.Wrap });
        toneSummary.Text = label.Length == 0 ? details : label;
        if (expanded) LayoutCard();
    }

    private BitmapImage? LoadToneArtwork(ToneEmoji emoji)
    {
        if (toneArtwork.TryGetValue(emoji, out var cached)) return cached;
        using var stream = typeof(SelectionToolsWindow).Assembly.GetManifestResourceStream($"WritingAssistant.Assets.SelectionTone.{emoji}.png");
        if (stream is null) return null;
        using var source = stream.AsRandomAccessStream();
        var image = new BitmapImage { DecodePixelWidth = 48 };
        image.SetSource(source);
        return toneArtwork[emoji] = image;
    }
}
