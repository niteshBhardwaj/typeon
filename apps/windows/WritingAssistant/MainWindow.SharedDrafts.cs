using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Net;
using TypeOn.Preferences;
using WritingAssistant.Engine;

namespace WritingAssistant;

public sealed partial class MainWindow
{
    private SharedDraft? sharedDraft;
    private (bool Local, bool Allowed, bool Owner)? sharingControls;
    private bool SharedDraftsAllowed => profiles?.Active is not null && workAccess.AllowsPersonalInference;
    private bool CanEditDraft => sharedDraft is null || sharedDraft.Info.Access >= DraftAccess.Edit;

    private void RefreshSharingControls()
    {
        if (draftLibrary is null)
            return;
        // Both typing and the policy timer reach this path. Only touch XAML
        // when the available actions change. Commands recheck access on use.
        bool local = sharedDraft is null;
        bool allowed = SharedDraftsAllowed;
        bool owner = sharedDraft?.Info.Access == DraftAccess.Owner;
        if (sharingControls == (local, allowed, owner))
            return;
        CopyDraftMenu.IsEnabled = local;
        ExportDraftMenu.IsEnabled = local;
        ShareDraftMenu.IsEnabled = local && allowed;
        OpenSharedMenu.IsEnabled = allowed;
        RefreshSharedMenu.IsEnabled = !local && allowed;
        CommentMenu.IsEnabled = !local && allowed;
        ManageSharesMenu.IsEnabled = owner && allowed;
        sharingControls = (local, allowed, owner);
    }

    private void DropSharedDraft(string message)
    {
        if (sharedDraft is null)
            return;
        ShowDraft("");
        DocumentStatus.Text = message;
    }

    private async void PublishSharedDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (sharedDraft is not null || CaptureSharedSession() is not { } session)
            return;
        var title = new TextBox { Header = "Shared draft title", MaxLength = SharedDraft.MaxTitleLength };
        if (savedDraft is not null)
            title.Text = savedDraft.Title;
        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = "Publish a copy of this draft to your TypeOn account service. You can choose who gets access after publishing.",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(title);
        var dialog = DraftDialog("Publish shared copy", "Publish", content);
        dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(title.Text);
        title.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(title.Text);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        string text = CheckedSharedDraftText();
        string name = CheckSharingRedaction(title.Text);
        var published = await SharedRequest(session, client => client.Publish(new(name, text), session.Token));
        if (published is not null)
            DocumentStatus.Text = "Shared copy published. Open it from Draft options to manage access.";
    });

    private async void OpenSharedDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (CaptureSharedSession() is not { } session)
            return;
        var drafts = await SharedRequest(session, client => client.List(session.Token));
        if (drafts is null)
            return;
        if (drafts.Length == 0)
        {
            DocumentStatus.Text = "There are no shared drafts for this account.";
            return;
        }
        int selected = await ChooseDraftItem("Open shared draft", "Draft", "Open",
            drafts.Select(draft => $"{draft.Title}  ·  {AccessLabel(draft.Access)}").ToArray());
        if (selected < 0 || !IsCurrent(session) || !await ResolveUnsavedDraft())
            return;
        if (await SharedRequest(session, client => client.Read(drafts[selected].Id, session.Token), drafts[selected].Id) is { } draft)
            ShowSharedDraft(draft);
    });

    private async void RefreshSharedDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (sharedDraft is not { } current || CaptureSharedSession() is not { } session)
            return;
        if (await SharedRequest(session, client => client.Read(current.Info.Id, session.Token), current.Info.Id) is not { } draft)
            return;
        if (draft.Info.Access < DraftAccess.Edit || !HasUnsavedDraft)
        {
            ShowSharedDraft(draft);
            return;
        }
        if (draft.Info.Revision == current.Info.Revision)
        {
            sharedDraft = draft;
            DocumentStatus.Text = "Your edits are still based on the current shared version.";
            return;
        }
        var dialog = DraftDialog("A newer shared version is available", "Load latest version",
            new TextBlock { Text = "Loading the latest version will discard your unsaved edits.", TextWrapping = TextWrapping.Wrap });
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && IsCurrent(session))
            ShowSharedDraft(draft);
    });

    private async Task<bool> SaveSharedDraft()
    {
        if (sharedDraft is not { } draft || !CanEditDraft || CaptureSharedSession() is not { } session)
            return false;
        string text = CheckedSharedDraftText();
        var updated = await SharedRequest(session,
            client => client.Save(draft.Info.Id, new(draft.Info.Revision, text), session.Token), draft.Info.Id);
        if (updated is null)
            return false;
        sharedDraft = updated;
        editorBaseline = Sample.Text;
        originalDraftText = updated.Text;
        if (draft.Info.Revision != updated.Info.Revision)
            InvalidateDraftChecks();
        SetSharedStatus(updated);
        return true;
    }

    private async void OpenDraftComments(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (sharedDraft is not { } current || CaptureSharedSession() is not { } session ||
            await SharedRequest(session, client => client.Read(current.Info.Id, session.Token), current.Info.Id) is not { } draft)
            return;
        if (draft.Info.Revision != current.Info.Revision || draft.Info.Access != current.Info.Access)
        {
            DocumentStatus.Text = "Refresh the shared draft to read comments for the current version.";
            return;
        }
        var comments = new StackPanel { Spacing = 10 };
        foreach (var comment in draft.Comments)
        {
            comments.Children.Add(new TextBlock
            {
                Text = $"{comment.Account}  ·  Version {comment.Revision}\n{comment.Text}",
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true
            });
        }
        if (draft.Comments.Length == 0)
            comments.Children.Add(new TextBlock { Text = "No comments yet." });
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(new ScrollViewer { MaxHeight = 220, Content = comments });
        var input = new TextBox { Header = $"Comment on saved version {draft.Info.Revision}", AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, MaxLength = SharedDraft.MaxCommentLength, MinHeight = 90, MaxHeight = 150 };
        var dialog = DraftDialog("Comments", "Post comment", content);
        if (draft.Info.Access >= DraftAccess.Comment)
        {
            content.Children.Add(input);
            dialog.IsPrimaryButtonEnabled = false;
            input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        }
        else
        {
            dialog.PrimaryButtonText = "";
            dialog.CloseButtonText = "Close";
        }
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        string text = CheckSharingRedaction(input.Text);
        var updated = await SharedRequest(session,
            client => client.Comment(draft.Info.Id, new(draft.Info.Revision, text), session.Token), draft.Info.Id);
        if (updated is not null)
            DocumentStatus.Text = $"Comment posted on version {updated.Info.Revision}.";
    });

    private async void ManageSharedDraft(object sender, RoutedEventArgs args) => await RunDraftCommand(async () =>
    {
        if (sharedDraft is not { Info.Access: DraftAccess.Owner } current || CaptureSharedSession() is not { } session ||
            await SharedRequest(session, client => client.Read(current.Info.Id, session.Token), current.Info.Id) is not { } draft)
            return;
        var content = new StackPanel { Spacing = 12 };
        if (draft.Grants.Length > 0)
            content.Children.Add(new TextBlock
            {
                Text = string.Join("\n", draft.Grants.Select(grant => $"{grant.Account}  ·  {AccessLabel(grant.Access)}")),
                TextWrapping = TextWrapping.Wrap
            });
        var account = new TextBox { Header = "TypeOn account ID", MaxLength = 64 };
        var access = new ComboBox { Header = "Access", ItemsSource = new[] { "View", "Comment", "Edit", "Remove access" },
            SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        content.Children.Add(account);
        content.Children.Add(access);
        var dialog = DraftDialog("Manage access", "Save access", content);
        dialog.IsPrimaryButtonEnabled = false;
        account.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = PreferenceAccount.ValidId(account.Text.Trim());
        if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            return;
        DraftAccess? role = access.SelectedIndex is >= 0 and < 3 ? (DraftAccess)(access.SelectedIndex + 1) : null;
        if (await SharedRequest(session, client => client.SetAccess(draft.Info.Id, new(account.Text.Trim(), role), session.Token)) is not null)
            DocumentStatus.Text = role is null ? "Access removed." : "Draft access saved.";
    });

    private void ShowSharedDraft(SharedDraft draft)
    {
        ShowDraft(draft.Text, shared: draft);
        SetSharedStatus(draft);
    }

    private void SetSharedStatus(SharedDraft draft) =>
        DocumentStatus.Text = $"Shared version {draft.Info.Revision} · {AccessLabel(draft.Info.Access)}";

    private static string AccessLabel(DraftAccess access) => access switch
    {
        DraftAccess.Owner => "Owner", DraftAccess.Edit => "Can edit",
        DraftAccess.Comment => "Can comment", _ => "Can view"
    };

    private string CheckedSharedDraftText()
    {
        string text = CurrentDraftText();
        DraftLibrary.ValidateText(text);
        return CheckSharingRedaction(text);
    }

    private string CheckSharingRedaction(string text)
    {
        if (ContentRedaction.Apply(text, workAccess.Redact).Ranges.Length != 0)
            throw new InvalidDataException("Remove protected text before sharing this draft.");
        return text;
    }

    private SharedDraftSession? CaptureSharedSession() =>
        SharedDraftsAllowed && profiles?.Active is { } account ? new(account, accountGeneration, contentRevoked.Token) : null;

    private bool IsCurrent(SharedDraftSession session) => SharedDraftsAllowed && !session.Token.IsCancellationRequested &&
        !preferenceLifetime.IsCancellationRequested && session.Generation == accountGeneration && profiles?.Active == session.Account;

    private async Task<T?> SharedRequest<T>(SharedDraftSession session, Func<SharedDraftClient, Task<T>> send, Guid? document = null)
        where T : class
    {
        if (!IsCurrent(session))
            return null;
        try
        {
            var result = await send(new SharedDraftClient(session.Account, ReadKey(session.Account)));
            return IsCurrent(session) ? result : null;
        }
        catch (Exception error) when (!IsCurrent(session) && IsPreferenceError(error))
        {
            return null;
        }
        catch (SharedDraftException error)
        {
            if (error.StatusCode is (HttpStatusCode.NotFound or HttpStatusCode.Unauthorized) && document is { } id &&
                sharedDraft?.Info.Id == id)
            {
                DropSharedDraft("This account can no longer open the shared draft.");
                return null;
            }
            DocumentStatus.Text = error.StatusCode switch
            {
                HttpStatusCode.Conflict => "The request conflicts with the current shared draft. Refresh it before trying again.",
                HttpStatusCode.Forbidden => "Your current access doesn’t allow that action. Refresh the shared draft.",
                HttpStatusCode.NotFound => "The draft, account, or sharing service isn’t available.",
                HttpStatusCode.BadRequest => "Check the title, text length, or account ID and try again.",
                _ => "The sharing service is unavailable. Try again."
            };
            return null;
        }
    }

    private sealed record SharedDraftSession(PreferenceAccount Account, int Generation, CancellationToken Token);
}
