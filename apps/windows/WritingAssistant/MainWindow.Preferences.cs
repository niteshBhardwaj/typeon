using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using TypeOn.Preferences;
using Windows.Security.Credentials;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private readonly PreferenceSyncClient sync = new();
    private readonly CancellationTokenSource preferenceLifetime = new();
    private PreferenceProfiles? profiles;
    private DispatcherQueueTimer? syncTimer;
    private PreferenceSnapshot writingSnapshot = new(1, PreferenceState.Empty().Read());
    private int accountGeneration;
    private bool syncing;
    private bool syncRequested;
    private bool connecting;

    private void InitializePreferences(PreferenceProfiles? saved)
    {
        Dialect.ItemsSource = PreferenceState.Dialects.Select(dialect => dialect.Label).ToArray();
        ProofreadingLanguage.ItemsSource = PreferenceState.Languages.Select(language => language.Label).ToArray();
        Dialect.SelectionChanged += (_, _) => UpdateEnglishControls();
        ProofreadingLanguage.SelectionChanged += (_, _) => UpdateEnglishControls();
        SavedAccounts.SelectionChanged += (_, _) => UpdateAccountControls();
        profiles = saved;
        try { PublishPreferences(profileChanged: true, initializing: true); }
        catch (Exception error) when (IsPreferenceError(error)) { profiles = null; }
        if (profiles is null)
        {
            UpdateAccountControls();
            WritingStatus.Text = "TypeOn couldn’t load your saved preferences.";
            return;
        }

        syncTimer = DispatcherQueue.CreateTimer();
        syncTimer.Interval = TimeSpan.FromSeconds(20);
        syncTimer.Tick += async (_, _) => await SyncPreferences();
        syncTimer.Start();
    }

    private void PublishPreferences(bool profileChanged = false, bool initializing = false)
    {
        if (profiles is null)
            return;

        var next = profiles.State.Read();
        var previous = writingSnapshot.Preferences;
        if (profileChanged || previous.Locale != next.Locale || previous.LanguageMode != next.LanguageMode ||
            previous.Options.Spelling != next.Options.Spelling ||
            previous.Options.Grammar != next.Options.Grammar || previous.Options.Punctuation != next.Options.Punctuation ||
            previous.Options.Tone != next.Options.Tone || previous.Options.Impact != next.Options.Impact ||
            !previous.Options.PersonalWords.SequenceEqual(next.Options.PersonalWords))
        {
            CloseReviewForPreferences();
            rewriteWindow?.Close();
            draftWindow?.Close();
            if (profileChanged) voiceWindow?.Close();
            candidate = null;
            dismissed.Clear();
            if (!initializing)
                TryUpdateDismissalHistory(() => { dismissedDocument.Clear(); return true; });
            Volatile.Write(ref writingSnapshot, new(writingSnapshot.Version + 1, next, profiles.Active));
            revision++;
            InvalidateInference();
            ResetSampleAnalysis();
            ScheduleLiveCheck();
            underline?.Update(null);
            focusMonitor.Invalidate();

            ProofreadingLanguage.SelectedIndex = Array.FindIndex(PreferenceState.Languages, language => language.Tag == next.LanguageMode);
            Dialect.SelectedIndex = Array.FindIndex(PreferenceState.Dialects, dialect => dialect.Locale == next.Locale);
            Spelling.IsChecked = next.Options.Spelling;
            Grammar.IsChecked = next.Options.Grammar;
            Punctuation.IsChecked = next.Options.Punctuation;
            ToneFeedback.IsChecked = next.Options.Tone;
            ImpactFeedback.IsChecked = next.Options.Impact;
            DictionaryWords.ItemsSource = next.Options.PersonalWords;
        }
        if (profileChanged)
        {
            ActiveAccount.Text = profiles.Active is { } account ? $"Signed in as {account.Id} ({new Uri(account.Endpoint).Authority})." :
                "Using preferences stored on this device.";
            SavedAccounts.ItemsSource = profiles.Accounts.Select(account => $"{account.Id} ({new Uri(account.Endpoint).Authority})").ToArray();
            SavedAccounts.SelectedIndex = profiles.Active is { } active ? Array.IndexOf(profiles.Accounts.ToArray(), active) : -1;
            UpdateAccountControls();
            ResetAccountTools();
        }
    }

    private void UpdateEnglishControls()
    {
        bool checksEnglish = ProofreadingLanguage.SelectedIndex >= 0 &&
            PreferenceState.Languages[ProofreadingLanguage.SelectedIndex].Tag is "auto" or "en";
        Dialect.IsEnabled = checksEnglish;
        ToneFeedback.IsEnabled = checksEnglish;
        ImpactFeedback.IsEnabled = checksEnglish && Dialect.SelectedIndex >= 0 &&
            PreferenceState.Dialects[Dialect.SelectedIndex].Locale == "en-US";
    }

    private async void SaveWritingPreferences(object sender, RoutedEventArgs args)
    {
        if (Dialect.SelectedIndex < 0 || ProofreadingLanguage.SelectedIndex < 0)
            return;
        var current = writingSnapshot.Preferences;
        string locale = PreferenceState.Dialects[Dialect.SelectedIndex].Locale;
        string language = PreferenceState.Languages[ProofreadingLanguage.SelectedIndex].Tag;
        var changes = new List<(string, string?)>();
        if (language != current.LanguageMode)
            changes.Add(("language", language));
        if (locale != current.Locale)
            changes.Add(("dialect", locale));
        if (Spelling.IsChecked != current.Options.Spelling)
            changes.Add(("spelling", Spelling.IsChecked == true ? "on" : "off"));
        if (Grammar.IsChecked != current.Options.Grammar)
            changes.Add(("grammar", Grammar.IsChecked == true ? "on" : "off"));
        if (Punctuation.IsChecked != current.Options.Punctuation)
            changes.Add(("punctuation", Punctuation.IsChecked == true ? "on" : "off"));
        if (ToneFeedback.IsChecked != current.Options.Tone)
            changes.Add(("tone", ToneFeedback.IsChecked == true ? "on" : "off"));
        if (ImpactFeedback.IsChecked != current.Options.Impact)
            changes.Add(("impact", ImpactFeedback.IsChecked == true ? "on" : "off"));
        if (ApplyPreferenceChanges(changes))
            await SyncPreferences();
    }

    private async void AddDictionaryWord(object sender, RoutedEventArgs args)
    {
        string word = DictionaryTerm.Text.Trim();
        if (PreferenceState.DictionaryKey(word) is not { } key)
        {
            WritingStatus.Text = "Enter one word using letters and optional apostrophes.";
            return;
        }
        if (ApplyPreferenceChanges([(key, word)]))
        {
            DictionaryTerm.Text = "";
            await SyncPreferences();
        }
    }

    private bool AddReviewWord(string word)
    {
        if (PreferenceState.DictionaryKey(word) is not { } key || !ApplyPreferenceChanges([(key, word)]))
            return false;
        _ = SyncPreferences();
        return true;
    }

    private async void RemoveDictionaryWord(object sender, RoutedEventArgs args)
    {
        if (DictionaryWords.SelectedItem is string word && PreferenceState.DictionaryKey(word) is { } key &&
            ApplyPreferenceChanges([(key, null)]))
            await SyncPreferences();
    }

    private bool ApplyPreferenceChanges(IEnumerable<(string Key, string? Value)> changes)
    {
        if (profiles is null)
            return false;
        try
        {
            profiles.Set(changes);
            PublishPreferences();
            WritingStatus.Text = "Preferences saved.";
            return true;
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            WritingStatus.Text = "TypeOn couldn’t save the preference change.";
            return false;
        }
    }

    private void UpdateAccountControls()
    {
        bool available = profiles is not null && !connecting;
        ConnectTypeOnAccount.IsEnabled = SyncAddress.IsEnabled = AccountId.IsEnabled = AccessKey.IsEnabled = available;
        SavedAccounts.IsEnabled = available && profiles?.Accounts.Count > 0;
        SwitchTypeOnAccount.IsEnabled = SavedAccounts.IsEnabled && SavedAccounts.SelectedIndex >= 0;
        SyncTypeOnAccount.IsEnabled = DisconnectTypeOnAccount.IsEnabled = available && profiles?.Active is not null;
    }

    private async void ConnectPreferenceAccount(object sender, RoutedEventArgs args)
    {
        if (profiles is null || connecting)
            return;
        string key = AccessKey.Password;
        AccessKey.Password = "";
        ConnectionStatus.Visibility = Visibility.Visible;
        var validation = PreferenceConnection.Validate(SyncAddress.Text, AccountId.Text, key, out var account);
        if (validation is not null)
        {
            ConnectionStatus.Text = validation.Message;
            Microsoft.UI.Xaml.Controls.Control field = validation.Field switch
            {
                ConnectionField.Address => SyncAddress,
                ConnectionField.AccountId => AccountId,
                _ => AccessKey,
            };
            field.Focus(FocusState.Keyboard);
            return;
        }
        ArgumentNullException.ThrowIfNull(account);
        connecting = true;
        UpdateAccountControls();
        ConnectionStatus.Text = "Connecting…";
        try
        {
            var remote = await sync.ExchangeAsync(account, key, PreferenceState.Empty(), preferenceLifetime.Token);
            if (preferenceLifetime.IsCancellationRequested)
                return;
            var locker = new PasswordVault();
            locker.Add(new PasswordCredential(VaultResource(account), account.Id, key));
            SwitchProfile(account);
            profiles.Merge(account, remote);
            PublishPreferences();
            ConnectionStatus.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            if (!preferenceLifetime.IsCancellationRequested)
                ConnectionStatus.Text = "TypeOn couldn't connect. Check the service address, account ID and access key.";
            return;
        }
        finally
        {
            connecting = false;
            if (!preferenceLifetime.IsCancellationRequested)
                UpdateAccountControls();
        }
        await SyncPreferences();
    }

    private async void SwitchPreferenceAccount(object sender, RoutedEventArgs args)
    {
        if (profiles is null || connecting || SavedAccounts.SelectedIndex < 0)
            return;
        var account = profiles.Accounts[SavedAccounts.SelectedIndex];
        try
        {
            _ = ReadKey(account);
            SwitchProfile(account);
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            SyncStatus.Text = "Connect this account with its access key before switching.";
            return;
        }
        await SyncPreferences();
    }

    private void SignOutPreferences(object sender, RoutedEventArgs args)
    {
        if (connecting || profiles?.Active is not { } account)
            return;
        try
        {
            var locker = new PasswordVault();
            locker.Remove(locker.Retrieve(VaultResource(account), account.Id));
        }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070490))
        {
            // The credential was already removed.
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            SyncStatus.Text = "TypeOn couldn’t remove the saved access key.";
            return;
        }
        try
        {
            SwitchProfile(null);
            SyncStatus.Text = "Signed out.";
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            SyncStatus.Text = "The key was removed. TypeOn couldn’t open the local preferences profile.";
        }
    }

    private void SwitchProfile(PreferenceAccount? account)
    {
        profiles!.Switch(account);
        ConnectionStatus.Visibility = Visibility.Collapsed;
        accountGeneration++;
        ClearPausedWriter();
        DropSharedDraft("Account changed. Open a shared draft with the current account.");
        guidedWriting?.Close();
        ResetManagedAccount();
        snippetWindow?.Close();
        CloseChat();
        SwitchWorkspaceProfile();
        PublishPreferences(profileChanged: true);
        SyncStatus.Text = "";
        WritingStatus.Text = "";
        DictionaryTerm.Text = "";
    }

    private async void SyncPreferencesNow(object sender, RoutedEventArgs args) => await SyncPreferences();

    private async Task SyncPreferences()
    {
        if (connecting || profiles?.Active is not { } account || preferenceLifetime.IsCancellationRequested)
            return;
        // Send one fresh snapshot for changes requested during the current exchange.
        if (syncing)
        {
            syncRequested = true;
            return;
        }
        syncRequested = false;
        int generation = accountGeneration;
        syncing = true;
        try
        {
            SyncStatus.Text = "Syncing…";
            var remote = await sync.ExchangeAsync(account, ReadKey(account), profiles.State, preferenceLifetime.Token);
            if (generation == accountGeneration && !preferenceLifetime.IsCancellationRequested && profiles.Merge(account, remote))
            {
                PublishPreferences();
                SyncStatus.Text = "Preferences synced.";
            }
        }
        catch (Exception error) when (IsPreferenceError(error))
        {
            if (generation == accountGeneration && !preferenceLifetime.IsCancellationRequested)
                SyncStatus.Text = "Sync unavailable. Changes are saved on this device.";
        }
        finally
        {
            syncing = false;
        }
        if (syncRequested || generation != accountGeneration)
            await SyncPreferences();
    }

    private static string ReadKey(PreferenceAccount account)
    {
        var credential = new PasswordVault().Retrieve(VaultResource(account), account.Id);
        credential.RetrievePassword();
        return credential.Password;
    }

    private static string VaultResource(PreferenceAccount account) => "TypeOn/Preferences/" + PreferenceProfiles.ProfileId(account);

    private static bool IsPreferenceError(Exception error) =>
        error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException
            or HttpRequestException or OperationCanceledException or JsonException or COMException;

    private sealed record PreferenceSnapshot(ulong Version, WritingPreferences Preferences, PreferenceAccount? Account = null);
}
