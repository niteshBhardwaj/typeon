using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.Graphics;
using WritingAssistant.Engine;

namespace WritingAssistant;

internal sealed class LocalMailReviewWindow : Window
{
    private const int MessageLimit = 16;
    private readonly Func<bool> canUse;
    private readonly Func<Exception, bool> storageError;
    private readonly MailReviewDismissals dismissals;
    private readonly CancellationTokenSource closing = new();
    private readonly List<MailItem> messages = [];
    private readonly ListBox inbox = new() { MaxHeight = 175 };
    private readonly TextBlock status = Message();
    private readonly TextBlock sender = Message();
    private readonly TextBlock subject = Message();
    private readonly TextBlock cue = Message();
    private readonly Button open = new() { Content = "Open .eml files" };
    private readonly Button dismiss = new() { Content = "Dismiss cue" };
    private readonly Button hideLabel = new() { Content = "Hide label" };
    private readonly TextBox body = new()
    {
        Header = "Message text", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, MaxHeight = 300,
    };
    private bool closed;
    private bool importing;

    public LocalMailReviewWindow(string directory, Func<bool> canUse, Func<Exception, bool> storageError)
    {
        this.canUse = canUse;
        this.storageError = storageError;
        dismissals = new(directory);
        Title = "TypeOn Mail Review";
        var page = new StackPanel { Padding = new(22), Spacing = 9, MaxWidth = 760 };
        Content = new ScrollViewer { Content = page };
        page.Children.Add(new TextBlock { Text = "Mail review", FontSize = 25 });
        page.Children.Add(new TextBlock
        {
            Text = "Open exported messages to see TypeOn cues and labels on this device.",
            TextWrapping = TextWrapping.Wrap,
        });
        page.Children.Add(open);
        page.Children.Add(status);
        page.Children.Add(inbox);
        page.Children.Add(subject);
        page.Children.Add(sender);
        page.Children.Add(cue);
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
        controls.Children.Add(dismiss);
        controls.Children.Add(hideLabel);
        page.Children.Add(controls);
        page.Children.Add(body);
        AutomationProperties.SetName(inbox, "Opened mail messages");
        AutomationProperties.SetLiveSetting(cue, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        open.Click += async (_, _) => await OpenFiles();
        inbox.SelectionChanged += (_, _) =>
        {
            status.Text = "";
            ShowSelected();
        };
        dismiss.Click += (_, _) => Hide(MailNotice.Cue);
        hideLabel.Click += (_, _) => Hide(MailNotice.Label);
        Closed += (_, _) =>
        {
            closed = true;
            closing.Cancel();
            if (!importing) closing.Dispose();
            messages.Clear();
        };
        page.Loaded += (_, _) =>
        {
            var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
            double scale = page.XamlRoot.RasterizationScale;
            int width = Math.Min((int)(730 * scale), work.Width);
            int height = Math.Min((int)(760 * scale), work.Height);
            AppWindow.MoveAndResize(new RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2,
                width, height));
        };
        ShowSelected();
    }

    private async Task OpenFiles()
    {
        if (closed || importing || !canUse()) return;
        importing = true;
        open.IsEnabled = false;
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".eml");
            var files = await picker.PickMultipleFilesAsync();
            if (closed || !canUse() || files is not { Count: > 0 }) return;
            var errors = new List<string>();
            LocalMailMessage? latest = null;
            var token = closing.Token;
            foreach (var file in files.Take(MessageLimit))
            {
                try
                {
                    var message = await LocalMailFile.Read(file.Path, token);
                    if (closed || !canUse()) return;
                    if (messages.Any(item => item.Message.Fingerprint == message.Fingerprint))
                    {
                        latest = message;
                        continue;
                    }
                    if (messages.Count >= MessageLimit)
                    {
                        errors.Add("Up to 16 messages can be open at once.");
                        break;
                    }
                    messages.Add(new(message, LocalMailReview.Evaluate(message)));
                    latest = message;
                }
                catch (Exception error) when (storageError(error) && !token.IsCancellationRequested)
                {
                    errors.Add(error is InvalidDataException ? error.Message : "TypeOn couldn’t open a selected message.");
                }
            }
            if (files.Count > MessageLimit) errors.Add("Only the first 16 selected files were considered.");
            RenderInbox(latest?.Fingerprint ?? Selected?.Item.Message.Fingerprint);
            status.Text = string.Join(" ", errors.Distinct());
        }
        catch (OperationCanceledException) when (closed) { }
        catch (Exception error) when (storageError(error))
        {
            if (!closed) status.Text = "TypeOn couldn’t open the selected messages.";
        }
        finally
        {
            importing = false;
            if (closed) closing.Dispose();
            else open.IsEnabled = messages.Count < MessageLimit;
        }
    }

    private MailRow? Selected => inbox.SelectedItem as MailRow;

    private void RenderInbox(string? fingerprint)
    {
        var rows = messages.Select(item => new MailRow(item,
            dismissals.IsDismissed(item.Message, MailNotice.Label) ? null : item.Suggestion?.LabelText)).ToArray();
        inbox.ItemsSource = rows;
        inbox.SelectedItem = rows.FirstOrDefault(row => row.Item.Message.Fingerprint == fingerprint) ?? rows.FirstOrDefault();
        ShowSelected();
    }

    private void ShowSelected()
    {
        var selected = Selected;
        inbox.Visibility = messages.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var visible = selected is null ? Visibility.Collapsed : Visibility.Visible;
        subject.Visibility = sender.Visibility = body.Visibility = visible;
        subject.Text = selected?.Item.Message.Subject ?? "";
        sender.Text = selected is null ? "" : $"From {selected.Item.Message.From}";
        body.Text = selected?.Item.Message.Body ?? "";
        bool showCue = selected?.Item.Suggestion is not null && !dismissals.IsDismissed(selected.Item.Message, MailNotice.Cue);
        cue.Text = showCue ? selected!.Item.Suggestion!.Cue : "";
        cue.Visibility = dismiss.Visibility = showCue ? Visibility.Visible : Visibility.Collapsed;
        hideLabel.Visibility = selected?.Label is not null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Hide(MailNotice notice)
    {
        if (!canUse() || Selected is not { } selected) return;
        try
        {
            dismissals.Dismiss(selected.Item.Message, notice);
            RenderInbox(selected.Item.Message.Fingerprint);
            status.Text = notice == MailNotice.Cue ? "Cue dismissed for this message." : "Label hidden for this message.";
            inbox.Focus(FocusState.Programmatic);
        }
        catch (Exception error) when (storageError(error))
        {
            status.Text = "TypeOn couldn’t save this dismissal.";
        }
    }

    private static TextBlock Message() => new() { TextWrapping = TextWrapping.Wrap };
    private sealed record MailItem(LocalMailMessage Message, MailReviewSuggestion? Suggestion);
    private sealed record MailRow(MailItem Item, string? Label)
    {
        public override string ToString() => Label is null ? Item.Message.Subject : $"{Item.Message.Subject} · {Label}";
    }
}
