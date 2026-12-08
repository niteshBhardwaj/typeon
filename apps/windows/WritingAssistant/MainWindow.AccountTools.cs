using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly AccountToolsClient accountTools = new();
    private CancellationTokenSource accountToolsLifetime = new();
    private ProgressReport? progress;
    private bool updatingProgress;
    private int lookupGeneration;
    private DispatcherQueueTimer? knowledgeExpiry;

    private void ResetAccountTools()
    {
        accountToolsLifetime.Cancel();
        accountToolsLifetime.Dispose();
        accountToolsLifetime = CancellationTokenSource.CreateLinkedTokenSource(preferenceLifetime.Token);
        updatingProgress = false;
        progress = null;
        ProgressSummary.Text = "";
        TermQuery.Text = "";
        ClearKnowledge("");
        bool signedIn = profiles?.Active is not null;
        FindCompanyTerms.IsEnabled = RefreshProgress.IsEnabled = signedIn;
        ChangeProgress.IsEnabled = false;
        ProgressStatus.Text = signedIn ? "Loading account progress…" : "Sign in under Writing preferences.";
        KnowledgeStatus.Text = signedIn ? "" : "Sign in under Writing preferences.";
        if (signedIn) _ = UpdateProgress(null);
    }

    private void ClearKnowledge(string status)
    {
        lookupGeneration++;
        knowledgeExpiry?.Stop();
        CompanyTerms.Children.Clear();
        KnowledgeStatus.Text = status;
    }

    private async void LookupCompanyTerms(object sender, RoutedEventArgs args)
    {
        if (profiles?.Active is not { } account) return;
        string text = TermQuery.Text;
        ClearKnowledge("");
        if (string.IsNullOrWhiteSpace(text))
        {
            KnowledgeStatus.Text = "Enter a term or passage to look up.";
            return;
        }
        int lookup = lookupGeneration;
        var cancel = accountToolsLifetime.Token;
        try
        {
            var catalog = await accountTools.ReadKnowledge(account, ReadKey(account), cancel);
            if (lookup != lookupGeneration || cancel.IsCancellationRequested) return;
            if (catalog is null)
            {
                KnowledgeStatus.Text = "This account has no company glossary.";
                return;
            }
            var terms = catalog.Match(text);
            KnowledgeStatus.Text = (terms.Length == 0 ? "No unambiguous company terms were found." :
                $"{terms.Length} company {(terms.Length == 1 ? "term" : "terms")} found.") +
                $" Checked at {catalog.CheckedAt.ToLocalTime():T}.";
            foreach (var term in terms)
            {
                var card = new StackPanel { Spacing = 4 };
                card.Children.Add(new TextBlock { Text = term.Term, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                card.Children.Add(new TextBlock { Text = term.Definition, TextWrapping = TextWrapping.Wrap });
                card.Children.Add(new TextBlock { Text = "Company glossary · " + term.List, TextWrapping = TextWrapping.Wrap });
                if (term.Contact is not null)
                    card.Children.Add(new TextBlock { Text = term.Contact, TextWrapping = TextWrapping.Wrap });
                if (term.Link is not null)
                    card.Children.Add(new HyperlinkButton { Content = "Open reference", NavigateUri = new(term.Link) });
                CompanyTerms.Children.Add(card);
            }
            if (terms.Length != 0)
            {
                if (knowledgeExpiry is null)
                {
                    knowledgeExpiry = DispatcherQueue.CreateTimer();
                    knowledgeExpiry.IsRepeating = false;
                    knowledgeExpiry.Tick += (_, _) => ClearKnowledge("The glossary expired. Look up the terms again.");
                }
                var maximum = TimeSpan.FromSeconds(10);
                var validity = terms.Where(term => term.ExpiresAt is not null)
                    .Select(term => term.ExpiresAt!.Value - catalog.CheckedAt).Append(maximum).Min();
                if (validity <= TimeSpan.Zero)
                    ClearKnowledge("The glossary expired. Look up the terms again.");
                else
                {
                    knowledgeExpiry.Interval = validity;
                    knowledgeExpiry.Start();
                }
            }
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            if (lookup == lookupGeneration) ClearKnowledge("Company terms are unavailable. Try again when connected.");
        }
    }

    private void ChangeAccountProgress(object sender, RoutedEventArgs args)
    {
        if (progress is { } report) _ = UpdateProgress(report.Consent is null);
    }

    private void RefreshAccountProgress(object sender, RoutedEventArgs args) => _ = UpdateProgress(null);

    private async Task UpdateProgress(bool? enabled)
    {
        if (updatingProgress || profiles?.Active is not { } account) return;
        var cancel = accountToolsLifetime.Token;
        updatingProgress = true;
        ChangeProgress.IsEnabled = RefreshProgress.IsEnabled = false;
        if (enabled == false) progress = null;
        try
        {
            string key = ReadKey(account);
            var report = enabled is { } value ? await accountTools.SetProgress(account, key, value, cancel) :
                await accountTools.ReadProgress(account, key, cancel);
            if (cancel.IsCancellationRequested) return;
            progress = report;
            ChangeProgress.Content = report.Consent is null ? "Opt in" : "Opt out and delete my counts";
            ProgressStatus.Text = report.Consent is null ? "Reporting is off." : "Reporting is on.";
            int count = report.Days.Sum(day => day.CorrectionsApplied);
            ProgressSummary.Text = $"{count} accepted {(count == 1 ? "correction" : "corrections")} over the past 30 UTC days.";
            if (report.CanViewTeam)
                ProgressSummary.Text += report.Team is { } team
                    ? $"\nTeam total · {team.CorrectionsApplied} accepted corrections from {team.Contributors} contributors."
                    : "\nTeam totals appear after at least two members contribute.";
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            if (cancel.IsCancellationRequested) return;
            progress = null;
            ProgressSummary.Text = "";
            ProgressStatus.Text = "Account reporting is unavailable. Refresh to check the current setting.";
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
            {
                updatingProgress = false;
                ChangeProgress.IsEnabled = progress is not null;
                RefreshProgress.IsEnabled = true;
            }
        }
    }

    private Action? CorrectionRecorder(DispatcherQueue queue)
    {
        if (progress?.Consent is not { } consent || profiles?.Active is not { } account) return null;
        var cancel = accountToolsLifetime.Token;
        return () =>
        {
            var correction = new ProgressEvent(Guid.NewGuid(), consent, DateTimeOffset.UtcNow);
            queue.TryEnqueue(async () =>
            {
                if (cancel.IsCancellationRequested || progress?.Consent != consent) return;
                try
                {
                    await accountTools.RecordCorrection(account, ReadKey(account), correction, cancel);
                    if (!cancel.IsCancellationRequested && progress?.Consent == consent) await UpdateProgress(null);
                }
                catch (Exception error) when (IsPreferenceError(error))
                {
                    if (!cancel.IsCancellationRequested && progress?.Consent == consent)
                        ProgressStatus.Text = "The correction was applied. Reporting could not confirm delivery.";
                }
            });
        };
    }
}
