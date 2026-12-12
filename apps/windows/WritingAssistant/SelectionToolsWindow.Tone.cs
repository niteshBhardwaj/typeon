using System.Drawing;
using System.Windows.Forms;
using WritingAssistant.Engine;
using WritingAssistant.Focus;

namespace WritingAssistant;

internal sealed partial class SelectionToolsWindow
{
    private readonly Panel tonePanel = new();
    private readonly Label toneSummary = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label toneTip = new() { Visible = false, BorderStyle = BorderStyle.FixedSingle, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Dictionary<TonePreset, CardButton> toneChoices = [];
    private readonly Dictionary<ToneEmoji, Image> toneArtwork = [];
    private TonePreset? selectedTone;
    private bool toneEnabled;
    private bool toneRequested;
    private CancellationTokenSource? toneCheck;

    private CardButton ToneButton => actionButtons[SelectionAction.Tone];
    private enum ToneEmoji { Speech, Urgent, Appreciative, Friendly, Professional, Direct, Neutral }

    private void InitializeToneControls()
    {
        surface.Controls.Add(toneTip);
        tonePanel.Controls.Add(toneSummary);
        foreach (TonePreset preset in Enum.GetValues<TonePreset>())
        {
            var option = Button(preset.ToString(), async () =>
            {
                if (context is null || selectedAction != SelectionAction.Tone || applying)
                    return;
                if (selectedTone == preset && (request is not null || replacement is not null || positive))
                    return;
                selectedTone = preset;
                await GeneratePreview();
            });
            toneChoices.Add(preset, option);
            tonePanel.Controls.Add(option);
        }
        ToneButton.MouseEnter += (_, _) => ShowToneTip();
        ToneButton.MouseLeave += (_, _) => toneTip.Hide();
        ToneButton.GotFocus += (_, _) =>
        {
            if (CardHasFocus)
                ShowToneTip();
        };
        ToneButton.LostFocus += (_, _) => toneTip.Hide();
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
        toneTip.Hide();
    }

    private void ShowToneFeedback(ToneEmoji? emoji, string label, string details)
    {
        Image? art = LoadToneArtwork(emoji ?? ToneEmoji.Speech);
        launcher.SetEmoji(emoji is null ? null : art);
        launcher.AccessibleDescription = emoji is null ? "" : label;
        ToneButton.SetEmoji(art);
        ToneButton.AccessibleDescription = details;
        toneTip.Text = details;
        toneSummary.Text = label.Length == 0 ? details : label;
        if (toneTip.Visible)
            LayoutToneTip();
    }

    private Image? LoadToneArtwork(ToneEmoji emoji)
    {
        if (toneArtwork.TryGetValue(emoji, out var cached))
            return cached;
        using var stream = typeof(SelectionToolsWindow).Assembly.GetManifestResourceStream($"WritingAssistant.Assets.SelectionTone.{emoji}.png");
        if (stream is null)
            return null;
        using var image = Image.FromStream(stream);
        return toneArtwork[emoji] = new Bitmap(image);
    }

    private void ShowToneTip()
    {
        if (!expanded || more || toneTip.Text.Length == 0)
            return;
        LayoutToneTip();
        toneTip.BringToFront();
        toneTip.Show();
    }

    private void LayoutToneTip()
    {
        int margin = Px(12);
        int width = Math.Max(1, Math.Min(Px(306), surface.Width - 2 * margin));
        int left = Math.Clamp(actions.Left + ToneButton.Right - width, margin, Math.Max(margin, surface.Width - margin - width));
        int top = actions.Bottom + Px(4);
        toneTip.Padding = new Padding(Px(8), Px(5), Px(8), Px(5));
        int height = TextRenderer.MeasureText(toneTip.Text, toneTip.Font, new Size(Math.Max(1, width - Px(20)), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        toneTip.SetBounds(left, top, width, Math.Max(1, Math.Min(height + Px(12), surface.Height - top - Px(3))));
    }

    private int LayoutTonePanel(int pad, int top, int width, int rowHeight)
    {
        toneSummary.SetBounds(0, 0, width, Px(23));
        int gap = Px(5);
        bool wrap = width < Px(326);
        int[] weights = wrap ? [1, 1, 1, 1] : [105, 78, 67, 95];
        int perRow = wrap ? 2 : toneChoices.Count;
        int total = wrap ? 2 : weights.Sum();
        int left = 0, weight = 0;
        int y = toneSummary.Bottom + gap;
        int i = 0;
        foreach (var button in toneChoices.Values)
        {
            weight += weights[i];
            int end = weight * (width + gap) / total;
            button.SetBounds(left, y, Math.Max(1, end - left - gap), rowHeight);
            left = end;
            if (++i % perRow == 0)
            {
                y += rowHeight + gap;
                left = weight = 0;
            }
        }
        tonePanel.SetBounds(pad, top, width, y);
        return tonePanel.Bottom + gap;
    }
}
