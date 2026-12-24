using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WritingAssistant.Engine;
using static WritingAssistant.FloatingSurface;
using MoveFocus = WritingAssistant.FloatingSurface;
using Forms = System.Windows.Forms;

namespace WritingAssistant;

internal sealed partial class ReviewWindow
{
    private FloatingSurface surface = null!;
    private readonly StackPanel reviewPage = new() { Spacing = 12, Padding = new Thickness(18) };
    private ScrollViewer ReviewSurface = null!;
    private readonly ComboBox Occurrences = Picker("Occurrences", "Suggestion");
    private readonly ListView DocumentOccurrences = Identify(new ListView
    {
        SelectionMode = ListViewSelectionMode.Single, SingleSelectionFollowsFocus = true,
        ItemTemplate = (DataTemplate)Application.Current.Resources["ReviewRowTemplate"],
        ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection(),
        MaxHeight = 215, CornerRadius = new CornerRadius(10),
    }, "DocumentOccurrences", "Writing suggestions");

    private readonly TextBlock DocumentScope = Label("DocumentScope");
    private readonly ComboBox DocumentFilter = Picker("DocumentFilter", "Filter suggestions by category");
    private readonly ComboBox Alternatives = Picker("Alternatives", "Replacement");
    private readonly TextBlock CategoryLabel = Identify(new TextBlock { Style = WorkspaceLayout.Style("EyebrowStyle") }, "CategoryLabel");
    private readonly TextBlock Change = Identify(new TextBlock { TextWrapping = TextWrapping.Wrap,
        FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, "Change");
    private readonly TextBlock popupOriginal = Identify(new TextBlock { TextWrapping = TextWrapping.Wrap,
        TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough }, "PopupOriginal");
    private readonly TextBlock suggestionPosition = Label("SuggestionPosition");
    private readonly TextBlock suggestionContext = Label("SuggestionContext");
    private readonly Button expandContext = ActionButton("ExpandSuggestionContext", "Show full context");
    private string? compactContext;
    private Suggestion? contextIssue;
    private string contextReplacement = "";
    private Border Preview = null!;
    private readonly StackPanel ExtraActions = new() { Spacing = 8 };
    private readonly TextBlock Explanation = Label("Explanation");
    private readonly TextBlock ToneDetails = Label("ToneDetails");
    private readonly TextBlock ImpactDetails = Label("ImpactDetails");
    private readonly TextBlock ReviewStatus = Label("ReviewStatus");
    private readonly TextBlock occurrencesLabel = Label("SuggestionLabel");
    private readonly TextBlock keyboardHint = Label("KeyboardHint");
    private readonly ActionRow suggestionChips = new();
    private readonly Button Primary = ActionButton("Primary", "Accept", true);
    private readonly Button AcceptAll = ActionButton("AcceptAll", "Accept all");
    private readonly Button Dismiss = ActionButton("Dismiss", "Dismiss");
    private readonly Button DismissAll = ActionButton("DismissAll", "Dismiss all");
    private readonly Button UndoDismissAll = ActionButton("UndoDismissAll", "Undo dismiss");
    private readonly Button MoreActions = ActionButton("MoreActions", "More actions");
    private readonly Button ExplainFix = ActionButton("ExplainFix", "Explain this fix");
    private readonly Button Improve = ActionButton("ImproveWriting", "Improve writing");
    private readonly Button ReviewDocument = ActionButton("ReviewDocument", "Review document");
    private readonly Button JumpToText = ActionButton("JumpToText", "Go to text");
    private readonly Button AddWord = ActionButton("AddWord", "Add to personal dictionary");
    private readonly Button Rewrite = ActionButton("Rewrite", "Rewrite paragraph…");
    private readonly Button Chat = ActionButton("Chat", "Open chat…");
    private readonly Button Pause = ActionButton("Pause", "Pause for one hour");
    private readonly Button ExcludeApp = ActionButton("ExcludeApp", "Exclude this app");
    private bool explanationExpanded;
    private bool reviewDark;
    private bool updatingChoices;

    protected override bool ShowWithoutActivation => showWithoutActivating || pointerInline;

    private static ComboBox Picker(string id, string name) =>
        Identify(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Header = name }, id, name);

    private void InitializeControls(bool taskbarForQa, bool launcher)
    {
        Text = "TypeOn Review";
        FormBorderStyle = taskbarForQa ? Forms.FormBorderStyle.FixedSingle : Forms.FormBorderStyle.None;
        StartPosition = Forms.FormStartPosition.Manual;
        AutoScaleMode = Forms.AutoScaleMode.None;
        Icon = TypeOnIcon.Large;
        ShowInTaskbar = taskbarForQa;
        TopMost = true;
        MinimizeBox = MaximizeBox = false;
        surface = new FloatingSurface(this);
        ReviewSurface = WorkspaceLayout.Scroll(reviewPage);
        AutomationProperties.SetName(ReviewSurface, "Suggestion review");
        var canvas = new Border { Style = WorkspaceLayout.Style("ShellCanvasStyle") };
        surface.Root.Children.Add(canvas);
        surface.Root.Children.Add(ReviewSurface);
        InitializeInlineControls();
        var title = WorkspaceLayout.Heading("Suggestions");
        var close = ActionButton("CloseReview", "Close");
        close.Click += (_, _) => CloseCard(restoreEditor: true);
        close.Visibility = Display(!launcher);
        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(title);
        Grid.SetColumn(close, 1);
        header.Children.Add(close);
        DocumentFilter.ItemsSource = Enum.GetValues<DocumentSuggestionFilter>()
            .Select(filter => filter == DocumentSuggestionFilter.All ? "All suggestions" : filter.ToString()).ToArray();
        // Keep the first Tab from a suggestion on its replacement or Accept,
        // regardless of whether the surrounding text needs expansion.
        Preview = WorkspaceLayout.Card(null, WorkspaceLayout.Actions(CategoryLabel, suggestionPosition), popupOriginal,
            Change, suggestionContext, Alternatives, WorkspaceLayout.Actions(Primary, AcceptAll, Dismiss, ExplainFix),
            Explanation, expandContext);
        expandContext.Visibility = Visibility.Collapsed;
        expandContext.Click += (_, _) => ToggleSuggestionContext();
        ExtraActions.Children.Add(WorkspaceLayout.Actions(JumpToText, ReviewDocument, DismissAll, AddWord));
        ExtraActions.Children.Add(WorkspaceLayout.Actions(Rewrite, Chat, Pause, ExcludeApp));
        foreach (var element in new FrameworkElement[] { header, WorkspaceLayout.Actions(occurrencesLabel, DocumentScope),
            DocumentFilter, suggestionChips, DocumentOccurrences, Occurrences, Preview, ReviewStatus, UndoDismissAll,
            WorkspaceLayout.Actions(Improve, MoreActions), ExtraActions, ToneDetails, ImpactDetails, keyboardHint })
            reviewPage.Children.Add(element);
        foreach (var label in new[] { DocumentScope, ReviewStatus, suggestionPosition, suggestionContext })
            WorkspaceLayout.CollapseWhenEmpty(label);
        AutomationProperties.SetLiveSetting(ReviewStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(Change, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(occurrencesLabel, AutomationLiveSetting.Polite);
        ReviewStatus.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) => UpdateInlineStatus());
        Occurrences.SelectionChanged += (_, _) => SelectSuggestion();
        DocumentOccurrences.SelectionChanged += (_, _) => SelectSuggestion();
        DocumentFilter.SelectionChanged += (_, _) => ChangeDocumentFilter();
        Alternatives.SelectionChanged += (_, _) => { if (!updatingChoices) SelectReplacement(); };
        Alternatives.DropDownOpened += (_, _) => trace?.Invoke("ReviewAlternativesOpened");
        Alternatives.DropDownClosed += (_, _) => trace?.Invoke("ReviewAlternativesClosed");
        WireAcceptance(Primary, AcceptReview);
        WireAcceptance(AcceptAll, AcceptDocumentSuggestions);
        Dismiss.Click += (_, _) => DismissReview();
        DismissAll.Click += (_, _) => DismissDocumentSuggestions(visibleDocumentSuggestions, allVisible: true);
        UndoDismissAll.Click += (_, _) => UndoDocumentDismissAll();
        MoreActions.Click += (_, _) => SetExtraActions(ExtraActions.Visibility != Visibility.Visible);
        ExplainFix.Click += (_, _) => ToggleExplanation();
        Improve.Click += (_, _) => OpenDraftTool(improve);
        ReviewDocument.Click += (_, _) => OpenDraftTool(reviewDocument);
        JumpToText.Click += (_, _) => RevealDocumentSuggestion();
        AddWord.Click += (_, _) => AddToDictionary();
        Rewrite.Click += (_, _) => OpenDraftTool(rewrite);
        Chat.Click += (_, _) => OpenDraftTool(chat);
        Pause.Click += (_, _) => PauseReview();
        ExcludeApp.Click += (_, _) => ExcludeCurrentApp();
        AutomationProperties.SetHelpText(Improve, "Preview improvements to the selection or current paragraph.");
        AutomationProperties.SetHelpText(UndoDismissAll, "Restore the suggestions from the last Dismiss all action.");
        AutomationProperties.SetHelpText(AcceptAll, "Apply the listed replacements as one undoable change.");
        AutomationProperties.SetHelpText(DismissAll, "Hide the listed suggestions for this draft without editing it.");
        foreach (Control control in new Control[] { Occurrences, DocumentOccurrences, DocumentFilter, Alternatives, Primary,
            AcceptAll, Dismiss, DismissAll, UndoDismissAll, MoreActions, JumpToText, ReviewDocument, ExplainFix, expandContext, Improve,
            AddWord, Rewrite, Chat, Pause, ExcludeApp })
            control.GotFocus += (_, _) => trace?.Invoke($"ReviewFocus{AutomationProperties.GetAutomationId(control)}");
        surface.Root.KeyDown += (_, args) =>
        {
            if (!args.Handled && args.Key == VirtualKey.Escape && (open || popup is not null))
                args.Handled = HandleReviewEscape();
        };
        surface.Root.PreviewKeyDown += ReviewKey;
        SetExtraActions(false);
        SetExplanationExpanded(false);
        SetTheme(reviewDark);
    }

    private static void WireAcceptance(Button button, Action<bool> accept)
    {
        // WinUI raises Click inside the Space key-up route. Keep the native
        // button behavior and skip pointer protection only during that route.
        bool releasingSpace = false;
        button.PreviewKeyUp += (_, args) => releasingSpace = args.Key == VirtualKey.Space;
        button.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, _) => releasingSpace = false),
            handledEventsToo: true);
        button.LostFocus += (_, _) => releasingSpace = false;
        button.Click += (_, _) =>
        {
            bool keyboard = releasingSpace;
            releasingSpace = false;
            accept(keyboard);
        };
    }

    private void ReviewKey(object sender, KeyRoutedEventArgs args)
    {
        if (!open || (popup is not null && popupPage != LauncherDestination.Suggestions)) return;
        if (args.Key == VirtualKey.Escape && (Alternatives.IsDropDownOpen || Occurrences.IsDropDownOpen || DocumentFilter.IsDropDownOpen))
        {
            args.Handled = HandleReviewEscape();
            return;
        }
        if (args.Key == VirtualKey.D && Forms.Control.ModifierKeys == Forms.Keys.Alt && dismissAndContinue is not null)
        {
            if (!args.KeyStatus.WasKeyDown) DismissAndContinue();
            args.Handled = true;
        }
        else if (inline)
            args.Handled = ProcessInlineKey(args.Key);
        else if (args.Key == VirtualKey.Down && Forms.Control.ModifierKeys == Forms.Keys.Alt &&
            FocusManager.GetFocusedElement(surface.Root.XamlRoot) is ComboBox picker)
        {
            picker.IsDropDownOpen = true;
            args.Handled = true;
        }
    }

    private bool HandleReviewEscape()
    {
        if (popup is not null && chrome?.DismissSearch() == true) return true;
        if (popup is not null && (!open || popupPage != LauncherDestination.Suggestions))
        {
            CloseCard(restoreEditor: true);
            return true;
        }
        if (Occurrences.IsDropDownOpen || Alternatives.IsDropDownOpen || DocumentFilter.IsDropDownOpen)
        {
            Occurrences.IsDropDownOpen = Alternatives.IsDropDownOpen = DocumentFilter.IsDropDownOpen = false;
            return true;
        }
        if (ExtraActions.Visibility == Visibility.Visible)
        {
            SetExtraActions(false);
            MoveFocus.Focus(MoreActions);
            return true;
        }
        if (!accepting && explanationExpanded)
        {
            SetExplanationExpanded(false);
            MoveFocus.Focus(ExplainFix);
            trace?.Invoke("ReviewExplanationClosed");
            return true;
        }
        trace?.Invoke("ReviewEscape");
        CloseCard(restoreEditor: true);
        return true;
    }

    private void ToggleExplanation()
    {
        if (!open || accepting || targetChanged || !currentRequest() || string.IsNullOrWhiteSpace(Explanation.Text)) return;
        SetExplanationExpanded(!explanationExpanded);
        trace?.Invoke(explanationExpanded ? "ReviewExplanationOpened" : "ReviewExplanationClosed");
        if (explanationExpanded)
        {
            Explanation.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            AnnounceExplanation();
        }
    }

    private void SetExplanationExpanded(bool expanded)
    {
        explanationExpanded = expanded;
        Explanation.Visibility = Display(expanded);
        ExplainFix.Content = expanded ? "Hide explanation" : "Explain this fix";
    }

    private void AnnounceExplanation() => Announce(Explanation.Text);

    private void Announce(string message)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(ReviewSurface) ??
            FrameworkElementAutomationPeer.CreatePeerForElement(ReviewSurface);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent,
            message, "TypeOnReview");
    }

    private void SetExtraActions(bool expanded)
    {
        ExtraActions.Visibility = Display(expanded);
        MoreActions.Content = expanded ? "Fewer actions" : "More actions";
        if (expanded) ExtraActions.StartBringIntoView();
    }

    public void SetTheme(bool dark)
    {
        reviewDark = dark;
        surface.SetTheme(dark);
        StylePopup();
    }
}
