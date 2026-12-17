# TypeOn preference sync

Run one instance of the service with a private, durable data directory and an HTTPS binding. Provision each account with an ID made of lowercase letters, digits, hyphens or underscores and a distinct random access key. Set `AccountKeys__<id>` to the SHA-256 hex digest of that key. In TypeOn, enter the service origin, account ID and original access key. TypeOn keeps the key in Windows Credential Locker. The preference route receives preference changes and dictionary words. The optional snippet and inference routes have their own payloads.

The personal dictionary, proofreading language, English dialect, spelling, grammar, punctuation, tone and buried-request settings sync with the account. App exclusions, checking pauses, badge placement and signed-out preferences stay on the Windows device.

The following PowerShell commands generate a key and start a loopback service for a single-machine test. Use a valid TLS certificate and an HTTPS binding for access from a second device. Use a different key per account and provision those keys securely.

```powershell
$key = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_')
$env:AccountKeys__test = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($key)))
$env:DataDirectory = Join-Path $PWD 'typeon-sync-data'
dotnet run --project .\services\preferences-sync --no-launch-profile -- --urls http://127.0.0.1:5079
```

Local changes take effect immediately. Signed-in clients retry sync in the background and can also sync on demand. Edits to different settings combine. For simultaneous changes to a setting, the ordinal-first value wins everywhere. A simultaneous removal wins over an add of the same word. Adding a word again after receiving its removal restores it. Keep the data directory backed up, including deletion records.

After building the Release solution, run the live sync smoke test in PowerShell 7 with a new test directory.

```powershell
.\services\preferences-sync\Test-Sync.ps1 -DataDirectory .\sync-smoke-data
```

To include the desktop client and guide management commands, use PowerShell 7 with .NET 10 and point to the Release application directory. The test runs on loopback with temporary keys and two synthetic accounts. It publishes a fixture guide, restarts the service, checks the stored text from the reader account, then verifies an update and rollback against the version history. Use a fresh data directory for every run.

```powershell
.\services\preferences-sync\Test-Sync.ps1 -DataDirectory .\desktop-sync-smoke-data -DesktopDirectory .\apps\windows\WritingAssistant\bin\Release\net10.0-windows10.0.19041.0\win-x64
```

The desktop run also checks managed application and domain exclusions, lease expiry and updated group membership after reconnection. Add `-CheckInference` to exercise desktop Chat with a disposable Node.js provider on loopback. This checks attachment, Rewrite and AI restrictions, email masking and revocation. The provider accepts only the expected masked prompt and returns a fixed reply. No model credentials are required.

## Shared drafts

Set `DraftSharing__Accounts__<id>` to a group ID for each provisioned personal account that can use shared drafts. Account IDs and group IDs use lowercase letters, digits, hyphens and underscores. Use the same group ID for users who may collaborate. Accounts with a managed policy cannot use the personal sharing routes.

In **Proofread → Draft options**, choose **Publish shared copy**, then open it through **Open shared draft**. The owner uses **Manage access** to grant View, Comment, or Edit to a TypeOn account ID, or remove access. Collaborators can find the draft using **Open shared draft**. Use **Refresh shared draft** to fetch the latest saved text and permissions. The service checks the role against current group membership for every request. The original local draft remains in the PC library if it was saved there.

The service stores shared text, comments and permissions under `shared-drafts` in its private data directory. Back up this folder along with preferences. Each edit and comment includes the expected text revision. A stale request returns HTTP 409. A newer version becomes the editor’s basis after refresh. The service retains the current shared text and version-stamped comments. Local version history belongs to the separate local library.

## Snippet collections

TypeOn stores personal snippets on the device in separate profiles for signed-out use and each connected account. For a shared collection, configure group membership on the service. Each group name follows the same format as an account ID. For example, set SnippetGroups__support__Members__alex to editor and SnippetGroups__support__Members__sam to reader. Both users also need their own provisioned account credentials. Editors publish and revise snippets. Readers can find and insert snippets in assigned collections.

Group membership is checked on each request. The picker refreshes shared collections every 15 seconds, clears them if the service is unreachable, and rechecks access and the snippet version before copying or inserting. Shared collections stay on the service. Changing membership in a reloadable appsettings.json takes effect at the next check. Changes to environment variables require restarting the service.

Open Snippets in TypeOn or use Ctrl+Shift+F8 from an editable field. Alt+Shift+S opens the creation form. In certified single-line Windows edit controls, a literal backslash at the start of a field or after whitespace shows the picker while focus stays in the draft. Click the picker or press Ctrl+Shift+F8 to use it. Escape leaves the backslash in the draft. Enter uses the preview from search or the results. One native Ctrl+Z restores the original draft. The picker offers Copy snippet where the native insertion route is unavailable.

Templates support required fields such as {{name}}, explicit choices such as {{response|Yes|No}}, and {{date}}. Blank or whitespace-only fields and unselected choices keep insertion disabled. A backslash escapes a brace, pipe or another backslash. Entered values are inserted as literal text. Preview uses the local date and formats it for the selected proofreading language or English dialect. Multiline templates can be copied.

After building the Release solution, run the group-isolation smoke test in PowerShell 7 with a new test directory.

```powershell
.\services\preferences-sync\Test-SnippetGroups.ps1 -DataDirectory .\snippet-smoke-data
```

### Bulk snippet import

In the Windows **Snippets** manager, select a collection and choose **Import JSON file**. The picker shows the accepted and rejected rows after processing. **Undo import** is available for the latest eligible batch. [File format, duplicate rules and undo behavior](../../fixtures/snippet-import/README.md)

Group editors can also post the same file as `application/json` to `POST /v1/snippets/{account}/{group}/imports` with their account's usual bearer key. The response contains the numbered `rows` with their outcome and accepted snippet ID and an optional `undoId`. The same account can use `POST /v1/snippets/{account}/{group}/imports/{undoId}/undo` while the receipt is current and its new snippets are unchanged. A successful undo returns HTTP 204. An unavailable receipt returns HTTP 409. The published collection and receipt are written together in the same file. Existing array-format collections are read automatically.

## Organization style guides and brand tones

Assign each provisioned account to one organization and group. Set three server configuration values named `StyleGuides__Accounts__<id>__Organization`, `StyleGuides__Accounts__<id>__Group`, and `StyleGuides__Accounts__<id>__Role`. The role is `reader` or `publisher`. A publisher can preview a draft guide, publish it, view history, and restore a retained revision only for that group. The server stores the last 20 revisions. Each successful publication or rollback creates a new version. Conflicting edits based on an earlier version receive HTTP 409.

A pack has a `rules` array and an optional `brand` profile. Rules match whole terms up to five words, with case sensitivity and locale set per rule. Supported rule locales are generic English, the five English dialects, French and Spanish. Higher priority wins when published rules overlap. Equal priorities favor the longer span, then earlier position and rule ID. A published rule takes precedence over an overlapping local suggestion or a personal dictionary entry. Local preferences still govern the ordinary checks, and turning tone feedback off also turns off brand-tone feedback. The three observed English tone signals are Direct, Urgent and Appreciative. A profile can favor or discourage those signals. Weak or unmatched evidence produces an uncertain result. [Example packs](../../fixtures/style-guides/task-39.json)

Use the PowerShell publishing console from the repository root. Save one guide pack from the example as a JSON file, then use the current version from `Read` as the expected version for a write. The console prompts for the account’s access key.

```powershell
.\services\preferences-sync\Manage-StyleGuide.ps1 -Action Read -Origin $guideOrigin -Account $publisher
.\services\preferences-sync\Manage-StyleGuide.ps1 -Action Preview -Origin $guideOrigin -Account $publisher -Pack .\guide.json
.\services\preferences-sync\Manage-StyleGuide.ps1 -Action Publish -Origin $guideOrigin -Account $publisher -Pack .\guide.json -ExpectedVersion 0
.\services\preferences-sync\Manage-StyleGuide.ps1 -Action History -Origin $guideOrigin -Account $publisher
.\services\preferences-sync\Manage-StyleGuide.ps1 -Action Rollback -Origin $guideOrigin -Account $publisher -ExpectedVersion 2 -RestoreVersion 1
```

The Windows app uses the account selected in Writing preferences. Word uses a guide connected in its task pane. Each check reads the current guide. If the service is unreachable or the account loses access, clients use local checking without the organization’s rules. Organization suggestions require a fresh version check before applying or copying. Draft text stays with the local checker.

## Knowledge Share

Provision read access through `Knowledge__Accounts__<id>__Organization`, `__Group`, and `__Role` settings under the same account. Use `reader` to consume definitions or `editor` to administer the assigned catalog. The service derives the scope from the authenticated account.

An editor imports a JSON array, with a stable ID, name, optional aliases, case sensitivity, definition, preset list label, and optional HTTPS reference, contact, and expiry per entry. Import updates entries with matching IDs. Use the catalog version for each write. Revoke a term by ID to remove its name and every alias. [Example preset](../../fixtures/knowledge/task-40-terms.json)

~~~powershell
.\services\preferences-sync\Manage-Knowledge.ps1 -Action Admin -Origin $origin -Account $editor
.\services\preferences-sync\Manage-Knowledge.ps1 -Action Import -Origin $origin -Account $editor -ExpectedVersion 0 -List .\fixtures\knowledge\task-40-terms.json
.\services\preferences-sync\Manage-Knowledge.ps1 -Action Revoke -Origin $origin -Account $editor -ExpectedVersion 1 -TermId relay-board
~~~

In Windows, sign in and open **Company terms**. Enter a term or paste a passage, then choose **Look up company terms**. Matching runs locally against whole names and aliases. Ambiguous aliases produce no definition. The display shows the last check time, and definitions clear within ten seconds or at the term’s expiry, whichever comes first. Offline lookup is unavailable. [Word setup](../../apps/word/README.md)

## Writing progress

In Windows, open **Writing progress** after signing in and choose **Opt in**. Reporting counts one correction after TypeOn verifies a successful edit from the review card. A copied or dismissed suggestion contributes zero. The event has a random ID, the current consent identifier, and a timestamp. The client reuses that event on a retry. The server stores receipt IDs and dates to prevent double-counting after restart. Reporting never includes drafts, original or replacement text, app names, or document details.

Each account can see its own daily totals for the last 30 UTC calendar days. Team access requires a `Reporting__Accounts__<id>__Organization` and `__Group` assignment and `__Role=manager`. Set `__Role=member` for other team accounts. Managers see a group total and contributor count once two opted-in accounts have reported a correction, with individual account totals available only to the signed-in account. Selecting **Opt out and delete my counts** clears saved counts on confirmation from the service and invalidates events tied to the earlier consent.

## Inference preview

For an authorized provider adapter, set **Inference__ProviderUrl** to its HTTPS endpoint and **Inference__ProviderKey** if it requires a bearer key. An HTTP loopback URL works for an isolated test. Give each provisioned account an **Inference__Accounts__<id>** value of **generation**, **chat**, or **both**. Automatic proofreading continues to use the local checker.

### Connect a ChatGPT plan on Windows

In TypeOn, open **Online proofreading → Continue with ChatGPT**. Sign in in your browser and approve ChatGPT plan usage if offered. Return to TypeOn and choose **Proofread with ChatGPT**. This desktop connection uses the eligible plan you authorize and requires no API key or local TypeOn service. The app sends the shown text only after you request a correction. [Using your ChatGPT plan in other apps](https://help.openai.com/en/articles/20001542-using-your-chatgpt-plan-in-other-apps-and-sites)

From an eligible editor, use **Ctrl+Shift+F9** to preview a correction. The existing native edit safeguards control whether TypeOn can apply the preview or offers Copy. Use **Manage ChatGPT usage** to review allowance and limits. **Sign out of ChatGPT in TypeOn** clears the device's credentials for the selected connection and attempts to revoke its session. TypeOn stores credentials encrypted for the current Windows user.

In Windows, open **Online proofreading** and choose **Proofread with TypeOn service** when a TypeOn service account is connected. The preview leaves the sample as entered. TypeOn cancels the preview if the sample or account changes and runs the local checker if the service fails.

With a connected account, select text in an eligible editor or place the caret in a paragraph and press **Ctrl+Shift+F9**. The badge’s **Rewrite paragraph** command also opens the panel. Choose **Proofread only** for spelling, grammar, punctuation and capitalization, **Rewrite** for style, or **Translate** for a different language or regional variant. Source language can be detected or chosen explicitly. Regional translations within the same language require an explicit source locale. Generate sends the shown selection and instructions to the configured service. Use **Keep terms unchanged** to protect exact words or phrases. Matching personal dictionary terms are protected the same way.

Accept applies one undoable replacement in certified single-line Windows edit controls after checking the exact draft and selection. Long selections are previewed paragraph by paragraph, up to 16 nonempty paragraphs and 24,000 UTF-16 units total. A paragraph over 4,000 UTF-16 units is reported individually. The panel offers plain-text copy for rich-text fields and multiple paragraphs. A whole-selection preview becomes available when each paragraph succeeds. Changing the draft cancels pending work and disables Accept. An already displayed result remains available to copy. Changing the action, languages, instructions or glossary clears the preview.

### Desktop chat

When **Connections** shows an active ChatGPT plan, **Chat** uses that plan automatically and labels replies **ChatGPT**. The same browser sign-in used for proofreading covers chat and requires no API key. Chat uses the TypeOn writing service when there is no active ChatGPT plan and a TypeOn account has chat access.

Open **Chat** from TypeOn for a message without context. To choose a passage, focus an eligible editor and press **Ctrl+Shift+F10**, or open its TypeOn review card and choose **Open chat**. Review the named source and exact text, choose **Attach passage**, and then choose **Send**. The attachment is a snapshot and stays selected across focus changes. **Remove attachment** clears that passage and cancels any pending response. **New chat** clears the window’s transcript, draft message and attachment.

Each turn sends the latest message and the attached text, if any. The source title and earlier turns stay in the window. Chat displays the response in its own window. Excluded and protected fields are filtered before capture, and changing accounts closes the chat window.

The authenticated **GET /v1/inference/{account}/capabilities** indicates whether chat and chat attachments are available. Accounts with **chat** or **both** have chat access. Set **Inference__ChatAttachments__<id>** to **false** to allow messages without attachments for an eligible account. The service rejects a nonempty chat passage from an attachment-restricted account before dispatching to the provider.

### Personal Voice

Configure the inference provider and give the account generation access. Set **Inference__PersonalVoice__<id>** to **true** on accounts that can save and use voice profiles. In TypeOn, open **Personal voice**, supply English message and document examples that you have permission to use, and choose **Analyze samples**. The Windows app analyzes them locally. Review and edit register, sentence length and contraction preferences before saving. The service stores only those traits and the profile revision.

In the paragraph rewrite panel, choose **My voice for messages** or **My voice for documents**. When you generate a preview, the service sends the selected passage and instructions built from that audience’s traits to the configured provider. It omits the original samples, account ID and profile revision. Review the preview for meaning and commitments before applying it. The desktop filter protects recognized names, written numbers and HTTP(S) links.

Use **Delete voice profile** in the Personal Voice window to remove the saved traits. Changing or deleting the profile invalidates earlier requests and previews. A signed-in account can delete its own profile after losing access to voice rewrites. The inference provider’s retention policy applies to passages it received.

The adapter receives a POST with schemaVersion, contextId, requestId, revision, operation, locale, passage and instruction. For **translate**, locale is the exact source and targetLocale is the requested language or regional variant. Treat protected terms in the instruction as literal strings. Return the same schemaVersion, contextId, requestId and revision with one to three plain-text alternatives. The gateway sends the provider credential and selected passage. Account credentials, document paths and app identities stay out of the provider request.

A grant authorizes one account, channel and revision for at most five minutes. Create it with a PUT to **/v1/inference/{account}/contexts/{contextId}** containing contextId, revision, channel and expiresAt. Operations **rewrite** and **translate** use the generation channel. **Chat** uses the chat channel. Submit with POST or cancel a request with DELETE at **/v1/inference/{account}/contexts/{contextId}/requests/{requestId}**. Cancel all work for that selection by deleting the grant. The client can resend an identical submission after a lost HTTP response while its grant is active. A service restart invalidates active grants. Start a new preview after a terminal error.

| Setting under Inference | Default |
| --- | --- |
| TimeoutMs, including queue time | 6000 |
| Concurrent, Queue | 2 active and 8 waiting |
| GenerationDaily, ChatDaily | 30 and 60 starts per account |
| PerMinute | 10 starts per minute for each account and channel |

Daily allowances reset at midnight UTC. Minute allowances reset at the next UTC minute. Usage is charged when work is admitted for provider dispatch. Replayed submissions, queue overflow, and work cancelled while waiting consume zero additional starts. Quota counters survive restart. The gateway holds pending text and replayable previews in memory only, clears the stored preview on revocation, and removes expired grants on periodic cleanup. The configured adapter's retention and deletion policy applies once it receives a request.
