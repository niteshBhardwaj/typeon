using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using TypeOn.Inference;
using Windows.Graphics;

namespace WritingAssistant;

internal sealed class PersonalVoiceWindow : Window
{
    private readonly Func<CancellationToken, Task<VoiceAccess?>>? load;
    private readonly Func<VoiceUpdate, CancellationToken, Task<VoiceAccess?>>? save;
    private readonly Func<Guid, CancellationToken, Task>? delete;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel settings = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private readonly StackPanel samples = new() { Spacing = 9 };
    private readonly TextBox messageSample = Sample("English message sample");
    private readonly TextBox documentSample = Sample("English document sample");
    private readonly CheckBox permission = new() { Content = "I have permission to use both samples." };
    private readonly Button refresh = new() { Content = "Refresh" };
    private readonly Button derive = new() { Content = "Analyze samples" };
    private readonly Button saveButton = new() { Content = "Save voice profile", IsEnabled = false };
    private readonly Button removeButton = new() { Content = "Delete voice profile" };
    private readonly TraitFields message = new("Messages");
    private readonly TraitFields document = new("Documents");
    private VoiceProfile? profile;
    private bool entitled;
    private bool closed;

    public PersonalVoiceWindow(Func<CancellationToken, Task<VoiceAccess?>>? load = null,
        Func<VoiceUpdate, CancellationToken, Task<VoiceAccess?>>? save = null,
        Func<Guid, CancellationToken, Task>? delete = null)
    {
        this.load = load;
        this.save = save;
        this.delete = delete;
        Title = "TypeOn Personal Voice";
        AppWindow.Resize(new SizeInt32(670, 770));
        var panel = new StackPanel { Padding = new(24), Spacing = 12, MaxWidth = 620 };
        panel.Children.Add(new TextBlock { Text = "Personal voice", FontSize = 26 });
        panel.Children.Add(Description("Use one voice for messages and another for documents. TypeOn analyzes the examples on this device and saves only the traits you choose."));
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        panel.Children.Add(status);
        panel.Children.Add(refresh);
        panel.Children.Add(settings);
        refresh.Click += async (_, _) => await LoadProfile();
        refresh.Visibility = load is null ? Visibility.Collapsed : Visibility.Visible;
        settings.Children.Add(samples);
        samples.Children.Add(Description("Use at least two sentences and 20 words per sample."));
        samples.Children.Add(messageSample);
        samples.Children.Add(documentSample);
        samples.Children.Add(permission);
        samples.Children.Add(derive);
        settings.Children.Add(message.Control);
        settings.Children.Add(document.Control);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        actions.Children.Add(saveButton);
        actions.Children.Add(removeButton);
        settings.Children.Add(actions);
        Content = new ScrollViewer { Content = panel };

        derive.Click += (_, _) => Analyze();
        saveButton.Click += async (_, _) => await SaveProfile();
        removeButton.Click += async (_, _) => await ConfirmDeletion();
        panel.Loaded += async (_, _) => await LoadProfile();
        Closed += (_, _) =>
        {
            closed = true;
            lifetime.Cancel();
            lifetime.Dispose();
        };
    }

    private async Task LoadProfile()
    {
        if (closed) return;
        if (load is null)
        {
            status.Text = "Sign in under Writing preferences to use Personal Voice.";
            return;
        }
        refresh.IsEnabled = false;
        settings.Visibility = Visibility.Collapsed;
        status.Text = "Checking Personal Voice access…";
        try
        {
            var access = await load(lifetime.Token);
            if (closed) return;
            if (access is null)
            {
                status.Text = "Personal Voice is unavailable for this account.";
                return;
            }
            Present(access.Profile, access.Enabled, !access.Enabled ? "This account can delete its existing profile." :
                access.Profile is null ? "Add samples to create your profile." : "Your voice profile is ready.");
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            if (!closed) status.Text = "TypeOn couldn’t load your voice profile. Try Refresh.";
        }
        finally { if (!closed) refresh.IsEnabled = true; }
    }

    private void Present(VoiceProfile? saved, bool enabled, string notice)
    {
        profile = saved;
        entitled = enabled;
        ClearSamples();
        samples.Visibility = saveButton.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        message.Reset(enabled ? saved?.Message : null);
        document.Reset(enabled ? saved?.Document : null);
        saveButton.IsEnabled = enabled && saved is not null;
        removeButton.Visibility = saved is null ? Visibility.Collapsed : Visibility.Visible;
        settings.Visibility = Visibility.Visible;
        status.Text = notice;
    }

    private void Analyze()
    {
        try
        {
            var messageTraits = VoiceEnrollment.Analyze(messageSample.Text, permission.IsChecked == true);
            var documentTraits = VoiceEnrollment.Analyze(documentSample.Text, permission.IsChecked == true);
            ClearSamples();
            message.Reset(messageTraits);
            document.Reset(documentTraits);
            saveButton.IsEnabled = true;
            status.Text = "Review or edit the suggested traits, then save your profile.";
            message.Control.StartBringIntoView();
        }
        catch (ArgumentException error) { status.Text = error.Message; }
    }

    private void ClearSamples()
    {
        messageSample.Text = "";
        documentSample.Text = "";
        permission.IsChecked = false;
    }

    private async Task SaveProfile()
    {
        if (save is null || !saveButton.IsEnabled) return;
        var update = new VoiceUpdate(profile?.Revision, message.Read(), document.Read());
        SetBusy(true);
        try
        {
            var access = await save(update, lifetime.Token);
            if (closed) return;
            if (access?.Profile is { } saved)
                Present(saved, true, "Voice profile saved.");
            else
                status.Text = "This account can no longer save a voice profile.";
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            if (!closed)
                status.Text = error is HttpRequestException { StatusCode: HttpStatusCode.Conflict }
                    ? "The profile changed elsewhere. Refresh before saving again."
                    : "TypeOn couldn’t save your voice profile.";
        }
        finally { if (!closed) SetBusy(false); }
    }

    private async Task ConfirmDeletion()
    {
        if (profile is not { } saved || delete is null) return;
        var confirm = new ContentDialog
        {
            XamlRoot = settings.XamlRoot,
            Title = "Delete your voice profile?",
            Content = "This removes your saved message and document traits.",
            PrimaryButtonText = "Delete profile",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary || closed) return;
        SetBusy(true);
        try
        {
            await delete(saved.Revision, lifetime.Token);
            if (!closed) Present(null, entitled, "Voice profile deleted.");
        }
        catch (Exception error) when (IsUnavailable(error))
        {
            if (!closed) status.Text = "TypeOn couldn’t confirm deletion. Refresh before trying again.";
        }
        finally { if (!closed) SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        refresh.IsEnabled = derive.IsEnabled = removeButton.IsEnabled = !busy;
        messageSample.IsEnabled = documentSample.IsEnabled = permission.IsEnabled = !busy;
        message.Control.IsEnabled = document.Control.IsEnabled = !busy;
        if (busy) saveButton.IsEnabled = false;
        else saveButton.IsEnabled = message.HasTraits && document.HasTraits;
    }

    private static bool IsUnavailable(Exception error) => error is IOException or InvalidDataException or JsonException or
        HttpRequestException or OperationCanceledException or ArgumentException or UnauthorizedAccessException or COMException;

    private static TextBlock Description(string value) => new() { Text = value, TextWrapping = TextWrapping.Wrap };

    private static TextBox Sample(string title) => new() { Header = title, AcceptsReturn = true, MaxLength = VoiceEnrollment.SampleLimit,
        TextWrapping = TextWrapping.Wrap, MinHeight = 62, MaxHeight = 128 };

    private sealed class TraitFields
    {
        private static readonly string[] Registers = ["Neutral", "Formal", "Conversational"];
        private static readonly string[] Lengths = ["Short", "Balanced", "Varied"];
        private readonly ComboBox register = new() { Header = "Register", ItemsSource = Registers };
        private readonly ComboBox sentenceLength = new() { Header = "Sentence length", ItemsSource = Lengths };
        private readonly CheckBox contractions = new() { Content = "Use contractions" };
        public Expander Control { get; }
        public bool HasTraits { get; private set; }

        public TraitFields(string label)
        {
            var panel = new StackPanel { Padding = new(0, 8, 0, 8), Spacing = 6 };
            panel.Children.Add(register);
            panel.Children.Add(sentenceLength);
            panel.Children.Add(contractions);
            Control = new Expander { Header = label, Content = panel, HorizontalAlignment = HorizontalAlignment.Stretch };
        }

        public void Reset(VoiceTraits? values)
        {
            HasTraits = values is not null;
            Control.Visibility = HasTraits ? Visibility.Visible : Visibility.Collapsed;
            register.SelectedIndex = values is null ? 0 : Array.FindIndex(Registers, item => item.Equals(values.Register, StringComparison.OrdinalIgnoreCase));
            sentenceLength.SelectedIndex = values is null ? 1 :
                Array.FindIndex(Lengths, item => item.Equals(values.SentenceLength, StringComparison.OrdinalIgnoreCase));
            contractions.IsChecked = values?.Contractions == true;
        }

        public VoiceTraits Read() => new(Registers[register.SelectedIndex].ToLowerInvariant(),
            Lengths[sentenceLength.SelectedIndex].ToLowerInvariant(), contractions.IsChecked == true);
    }
}
