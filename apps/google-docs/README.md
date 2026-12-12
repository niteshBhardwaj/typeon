# TypeOn for Google Docs

Select a passage in one body paragraph or list item, open **TypeOn → Review selected text**, and choose **Check selection**. The sidebar shows spelling, grammar and other local checker suggestions. **Go to text** selects the exact occurrence and returns focus to Docs. You can jump to another suggestion from the same review.

### Accept a correction

When multiple replacements are available, choose the wording before copying or applying a change. **Undo dismiss** restores the last dismissed suggestion and its choice. After two or more dismissals, **Restore all** returns every card to its original position and focuses the last one you dismissed. Clearing the review or checking a new selection clears this history.

In a paired Chrome or Edge tab, choose **Accept**. TypeOn rechecks the exact occurrence, applies one native text replacement or Delete, and checks the resulting text and its formatting. Undo uses **Ctrl+Z** in Docs. This mode uses Chrome’s debugger permission to deliver native input to the paired editor. The debugger attaches briefly for each correction. [Chrome debugger permission](https://developer.chrome.com/docs/extensions/reference/api/debugger) · [Google Docs keyboard shortcuts](https://support.google.com/docs/answer/179738?hl=en)

If a Docs or extension request goes unanswered for 15 seconds, the sidebar releases its controls. An edit may already have reached the document. Check the text before retrying an unconfirmed edit. TypeOn never repeats it automatically. If the editor loses focus, select the passage again and choose **Check selection**.

Accept requires the correction and the characters on either side to share one formatting run. This lets Docs inherit the destination formatting. For a correction at a formatting boundary, in a link, or at the edge of the text, use **Go to text** and edit it in Docs.

**Paste manually** is also available in a paired tab. Without the extension, **Prepare edit** starts the same workflow. After TypeOn copies the replacement and selects the text, press **Ctrl+Shift+V** in Docs or **Delete** for a removal. If the browser denies clipboard access or takes longer than 15 seconds to respond, copy the selected replacement in the sidebar with **Ctrl+C**, then choose **Return to correction**. TypeOn checks the target again before returning focus.

TypeOn verifies the document, tab, position, and original wording before either handoff. Editing the passage or switching to a different selection requires a fresh check. The limit is 4,096 UTF-16 code units in one text element. Multiple elements, headers, footers, and footnotes are outside this scope. [Google Docs formatting runs](https://developers.google.com/apps-script/reference/document/text#getTextAttributeIndices()) · [Sidebar focus](https://developers.google.com/apps-script/guides/html/reference/host#editorfocus)

Apps Script returns the selected excerpt to the sidebar in the same Google Doc. The packaged Rust checker runs in the browser. The sidebar sends no draft text to a TypeOn service and saves no draft history. The script requests current-document access and permission to display the sidebar. [Container-bound scripts](https://developers.google.com/apps-script/guides/bound) · [Google Docs document scopes](https://developers.google.com/apps-script/reference/document/document#getselection)

## Build

From the repository root, run `.\apps\google-docs\build.ps1`. Add `-Offline` when Cargo's dependencies are already available. The build puts `appsscript.json`, `Code.gs`, and the self-contained `Sidebar.html` in `apps/google-docs/dist`, alongside the checker’s lexicon license. The Chrome and Edge extension is in `apps/google-docs/dist-native`. The sidebar embeds the same WebAssembly checker as the browser companion.

## Load into an isolated test document

1. Open a new Google Doc that contains synthetic fixture text. Choose **Extensions → Apps Script** to create its bound script. In **Project Settings**, find the Script ID and enable display of the manifest if you plan to edit it in the browser.
2. Copy the three generated files into that project, using a script file named **Code** and an HTML file named **Sidebar**. For a command-line upload, use Google’s `clasp` tool with the generated folder as its project directory and a local `.clasp.json` containing the Script ID. Run `clasp push` only against the isolated test project. [Google’s clasp guide](https://developers.google.com/apps-script/guides/clasp)
3. Reload the test document, open **TypeOn → Review selected text**, and approve Google’s current-document and sidebar permissions when prompted. Select a fixture passage and choose **Check selection**. [Google Docs sidebars](https://developers.google.com/apps-script/guides/dialogs)
4. For one-click Accept, use **Load unpacked** from the Chrome or Edge extensions page to load `apps/google-docs/dist-native`. In the Docs tab, open the **TypeOn for Google Docs** extension and choose **Get pairing code**. Choose **Copy code** and paste it into **Connect one-click Accept** in the TypeOn sidebar. Then check a selection and choose **Accept**. Pair again after reopening the sidebar. [Chrome unpacked extensions](https://developer.chrome.com/docs/extensions/get-started/tutorial/hello-world) · [Edge extension sideloading](https://learn.microsoft.com/en-us/microsoft-edge/extensions/getting-started/extension-sideloading)

Run the local checks with `node --test .\apps\google-docs\accept.test.mjs .\apps\google-docs\native.test.mjs`. The consolidated pass covers pairing, one-click replacement, formatting, focus, and one native Ctrl+Z in Google Docs. [Consolidated acceptance plan](../../docs/desktop-build-plan/11-feature-batch-and-test-plan.md)
