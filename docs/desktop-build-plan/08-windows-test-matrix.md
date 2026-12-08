# Windows feature-by-host test matrix

[Feature checklist](07-feature-inventory.md) · [Host implementation](03-host-integrations.md) · [Release criteria](06-testing-and-release.md)

**The cells are test assignments.** The [TASK-50 audit](../../evidence/TASK-50-release-audit.md) records the outcome and limits of each assigned check. Click a feature ID for its acceptance procedure. Each platform column identifies a Windows app, shell, browser, or explicitly labeled companion surface. The letters specify what to test.

| Cell | What to do |
|---|---|
| **T** | Run the defined positive acceptance test on this build and field. |
| **P** | Probe capability or vendor availability first. Record the UI and supported operations, then run the test or document a limited fallback. |
| **N** | Run a negative test. The native feature should be unavailable in this surface for the scoped workflow. |
| **—** | No test assigned for this combination. Coverage here makes no product claim. |

For Word-only native checks, browser-companion tests have their own scope. For permission, entitlement, and sensitive-field rows, also test a denied or excluded case on every positive host. A probe that produces a working badge still needs a separate check for word geometry, edit application, and Undo.

## Test surfaces

| Code | Surface | Where to test |
|---|---|---|
| WIN | Windows shell | Tray, settings, account, startup, updates, shortcuts and managed deployment. |
| NP | Notepad | Probe the installed control and duplicate words in wrapped text. The separate Win32 fixture cannot certify Notepad. |
| SC | Scrivener for Windows | Test the main editor, a split editor, a document switch, and list navigation in a long draft. |
| IA | iA Writer for Windows | Test a long Markdown draft, edit versus preview, section navigation, zoom and native Undo. |
| WD | Word desktop | Test document body, tables, Read Mode, tracked changes, coauthor edits and Undo. Record the Microsoft 365 channel, add-in state and account. |
| OC | Classic Outlook | Test subject, inline reply, popped-out composer, signature and incoming mail. |
| ON | New Outlook | Repeat as an independent client, including long rewrites and moving between drafts. |
| PP | PowerPoint | Test slide text boxes separately from notes. Move the shape, zoom and switch slides. |
| XL | Excel | Test text cells in edit mode and the formula bar separately. Protect formulas and neighboring cells. |
| NT | OneNote | Test a paragraph, separate note container and page switch while a card is open. |
| TM | Teams | Test direct message and threaded reply, mentions, rich formatting and Enter-to-send. |
| SL | Slack | Test channel and thread drafts, mentions, emoji, workspace switch and keyboard navigation. |
| DC | Discord | Test the composer and ensure ordinary writing suggestions do not appear in message history. |
| WA | WhatsApp | Test a message draft and file-preview caption; verify that review never sends either. |
| CH | Chrome on Windows | Use a clean profile. Test each site and native-only vs companion-enabled mode independently. |
| ED | Edge on Windows | Repeat the Chrome site list in Edge with independent version, profiles and results. |
| FF | Firefox on Windows | Probe desktop-only behavior, then separately test eligible Firefox extension workflows. Record capabilities for each site and product surface. |
| GO | Go-style Windows workspace | Record installed workspace, agent version, plan and permitted connectors. This is optional companion scope. |
| AD | Account/admin console | Test configuration as admin and ordinary member. Verify desktop policy application in a second run. |
| CV | Canvas assignment | Education handoff. Use an assignment configured for Authorship and verify the recipient view. |

**Browser runs.** In both Chrome and Edge test a plain input, webmail compose, Word Online, Google Docs, and a named long-form site such as Notion or Confluence. First disable all extensions and leave only the Windows client active. Then test the companion extension with native overlays suppressed. Repeat on a blocked site, a password field, a read-only control and a second tab. Record site, integration mode, browser build and whether the result is native, delegated or unavailable. A companion-only pass cannot close a native-only claim.

## Test assignments

Only features with an assignment in a panel appear in that panel. Each required cell needs its own result; a pass in classic Outlook cannot close the new Outlook cell.

### Windows shell and Office

| Feature | WIN | WD | OC | ON | PP | XL | NT |
|---|---|---|---|---|---|---|---|
| [W01](07-feature-inventory.md#w01) Install, sign in, update and quit | T | — | — | — | — | — | — |
| [W02](07-feature-inventory.md#w02) Managed silent deployment | T | — | — | — | — | — | — |
| [W03](07-feature-inventory.md#w03) Floating badge and issue count | — | T | T | T | T | T | T |
| [W04](07-feature-inventory.md#w04) Drag widget, remember anchor, collapse | — | T | T | T | T | T | T |
| [W05](07-feature-inventory.md#w05) Inline underlines and clickable targets | — | T | T | T | T | T | T |
| [W06](07-feature-inventory.md#w06) Review, explain, accept, dismiss and Undo | — | T | T | T | T | T | T |
| [W07](07-feature-inventory.md#w07) Review-all list and cursor-relative scope | — | T | — | — | — | — | — |
| [W08](07-feature-inventory.md#w08) Individual draggable Office suggestion cards | — | — | T | T | T | T | T |
| [W09](07-feature-inventory.md#w09) Screen-edge tab and review panel | T | T | P | P | — | — | — |
| [W10](07-feature-inventory.md#w10) Keyboard commands and focus restoration | T | T | T | T | P | P | P |
| [W11](07-feature-inventory.md#w11) Screen reader review | T | T | T | T | P | P | P |
| [W12](07-feature-inventory.md#w12) Pause, block an app/site and unblock | T | T | T | T | P | P | P |
| [W13](07-feature-inventory.md#w13) Sensitive-field suppression | — | P | T | T | P | P | P |
| [W14](07-feature-inventory.md#w14) Motion, contrast and multiple displays | T | T | T | T | P | P | P |
| [L01](07-feature-inventory.md#l01) Spelling and ranked replacements | — | T | T | T | T | T | T |
| [L02](07-feature-inventory.md#l02) Grammar and agreement | — | T | T | T | T | T | T |
| [L03](07-feature-inventory.md#l03) Punctuation, casing and spacing | — | T | T | T | T | T | T |
| [L04](07-feature-inventory.md#l04) Clarity, concision and full-sentence edits | — | T | T | T | P | P | P |
| [L05](07-feature-inventory.md#l05) Engagement and vocabulary enhancements | — | T | T | T | P | P | P |
| [L06](07-feature-inventory.md#l06) Fluency and inclusive language | — | T | T | T | P | P | P |
| [L07](07-feature-inventory.md#l07) Tone detection and toggle | — | T | T | T | P | P | P |
| [L08](07-feature-inventory.md#l08) Delivery and tone rewrites | — | T | T | T | P | P | P |
| [L09](07-feature-inventory.md#l09) Strategic or impact suggestions | — | T | T | T | — | — | — |
| [L10](07-feature-inventory.md#l10) Personal dictionary | T | T | T | P | — | — | — |
| [L11](07-feature-inventory.md#l11) Five English dialects | T | T | T | P | — | — | — |
| [L12](07-feature-inventory.md#l12) Personal suggestion-category preferences | T | T | T | P | — | — | — |
| [L13](07-feature-inventory.md#l13) Automatic language detection and multilingual correctness | — | T | T | T | P | P | P |
| [L14](07-feature-inventory.md#l14) Multilingual clarity, fluency and concision | — | T | T | T | — | — | — |
| [L15](07-feature-inventory.md#l15) Consistency across a document | — | P | P | P | — | — | — |
| [A01](07-feature-inventory.md#a01) Selected passage and paragraph rewrite controls | — | T | T | T | P | P | P |
| [A02](07-feature-inventory.md#a02) Custom revision, retry, insert, accept or copy | — | T | T | T | P | P | P |
| [A03](07-feature-inventory.md#a03) Multilingual paragraph rewrites | — | T | T | T | — | — | — |
| [A04](07-feature-inventory.md#a04) Translation and regional choices | — | T | T | T | P | P | P |
| [A05](07-feature-inventory.md#a05) Compose and insert a draft | — | T | T | T | — | — | — |
| [A06](07-feature-inventory.md#a06) Brainstorm, outline and contextual prompts | — | T | T | T | — | — | — |
| [A07](07-feature-inventory.md#a07) Suggested email replies | — | — | T | T | — | — | — |
| [A08](07-feature-inventory.md#a08) Desktop AI chat, summaries and feedback | T | T | T | T | — | — | — |
| [A09](07-feature-inventory.md#a09) Active-window context and attachment choice | — | T | T | T | — | — | — |
| [A10](07-feature-inventory.md#a10) Personal voice profiles and voice rewrites | — | T | T | T | — | — | — |
| [A11](07-feature-inventory.md#a11) Usage allowances and service interruption | T | P | P | P | — | — | — |
| [D01](07-feature-inventory.md#d01) Plagiarism scan and matched sources | — | T | N | N | N | N | N |
| [D02](07-feature-inventory.md#d02) Copy citations for a source match | — | T | — | — | — | — | — |
| [D03](07-feature-inventory.md#d03) AI-generated-text estimate | — | T | N | N | N | N | N |
| [D04](07-feature-inventory.md#d04) Start, pause and stop Authorship in Word | — | T | N | N | N | N | N |
| [D05](07-feature-inventory.md#d05) Distinguish typed, proofreading and generative edits | — | T | — | — | — | — | — |
| [D06](07-feature-inventory.md#d06) External paste-source and AI-source attribution | — | T | — | — | — | — | — |
| [D07](07-feature-inventory.md#d07) Authorship breakdown, replay and sharing | — | T | — | — | — | — | — |
| [D08](07-feature-inventory.md#d08) Submit report for a Canvas assignment | — | T | — | — | — | — | — |
| [T01](07-feature-inventory.md#t01) Personal snippets and shortcuts | — | T | T | T | P | P | P |
| [T02](07-feature-inventory.md#t02) Shared snippet collections and groups | — | T | T | P | — | — | — |
| [T03](07-feature-inventory.md#t03) Advanced snippet form fields | — | T | T | T | — | — | — |
| [T04](07-feature-inventory.md#t04) Bulk snippet import | — | T | — | — | — | — | — |
| [T05](07-feature-inventory.md#t05) Team style rules and explanations | — | T | T | T | P | P | P |
| [T06](07-feature-inventory.md#t06) Brand-tone alignment | — | T | T | T | — | — | — |
| [T07](07-feature-inventory.md#t07) Knowledge Share term cards | — | T | P | P | — | — | — |
| [T08](07-feature-inventory.md#t08) Knowledge Share aliases, lists and admin edits | — | T | P | P | — | — | — |
| [T09](07-feature-inventory.md#t09) Progress and team analytics handoff | P | — | — | — | — | — | — |
| [E01](07-feature-inventory.md#e01) Managed Mode and organization sign-in | T | — | — | — | — | — | — |
| [E02](07-feature-inventory.md#e02) Available, managed or blocked client | T | — | — | — | — | — | — |
| [E03](07-feature-inventory.md#e03) Group or organization app exclusions | T | T | T | T | P | P | P |
| [E04](07-feature-inventory.md#e04) Domain restrictions and subdomains | T | — | — | — | — | — | — |
| [E05](07-feature-inventory.md#e05) DLP before remote checking | T | T | T | T | — | — | — |
| [E06](07-feature-inventory.md#e06) Confidential mode for labeled Word files | — | T | — | — | — | — | — |
| [E07](07-feature-inventory.md#e07) Feature and agent access by policy | T | T | — | — | — | — | — |
| [G01](07-feature-inventory.md#g01) Enable Go and select an agent | T | — | — | — | — | — | — |
| [G08](07-feature-inventory.md#g08) Knowledge Checker and cited evidence | — | P | P | P | — | — | — |
| [G12](07-feature-inventory.md#g12) Proactive cues and email labeling | — | — | P | P | — | — | — |

### Windows editors and messaging

| Feature | NP | SC | IA | TM | SL | DC | WA |
|---|---|---|---|---|---|---|---|
| [W03](07-feature-inventory.md#w03) Floating badge and issue count | P | P | P | P | P | P | P |
| [W04](07-feature-inventory.md#w04) Drag widget, remember anchor, collapse | P | P | P | P | P | P | P |
| [W05](07-feature-inventory.md#w05) Inline underlines and clickable targets | P | P | P | P | P | P | P |
| [W06](07-feature-inventory.md#w06) Review, explain, accept, dismiss and Undo | P | P | P | P | P | P | P |
| [W07](07-feature-inventory.md#w07) Review-all list and cursor-relative scope | P | T | T | — | — | — | — |
| [W09](07-feature-inventory.md#w09) Screen-edge tab and review panel | P | P | P | P | P | P | P |
| [W10](07-feature-inventory.md#w10) Keyboard commands and focus restoration | P | P | P | P | P | P | P |
| [W11](07-feature-inventory.md#w11) Screen reader review | P | P | P | P | P | P | P |
| [W12](07-feature-inventory.md#w12) Pause, block an app/site and unblock | P | P | P | P | P | P | P |
| [W13](07-feature-inventory.md#w13) Sensitive-field suppression | P | P | P | P | P | P | P |
| [W14](07-feature-inventory.md#w14) Motion, contrast and multiple displays | P | P | P | P | P | P | P |
| [L01](07-feature-inventory.md#l01) Spelling and ranked replacements | P | P | P | P | P | P | P |
| [L02](07-feature-inventory.md#l02) Grammar and agreement | P | P | P | P | P | P | P |
| [L03](07-feature-inventory.md#l03) Punctuation, casing and spacing | P | P | P | P | P | P | P |
| [L04](07-feature-inventory.md#l04) Clarity, concision and full-sentence edits | P | P | P | P | P | P | P |
| [L05](07-feature-inventory.md#l05) Engagement and vocabulary enhancements | P | P | P | P | P | P | P |
| [L06](07-feature-inventory.md#l06) Fluency and inclusive language | P | P | P | P | P | P | P |
| [L07](07-feature-inventory.md#l07) Tone detection and toggle | P | P | P | P | P | P | P |
| [L08](07-feature-inventory.md#l08) Delivery and tone rewrites | P | P | P | P | P | P | P |
| [L09](07-feature-inventory.md#l09) Strategic or impact suggestions | — | — | — | P | P | P | P |
| [L13](07-feature-inventory.md#l13) Automatic language detection and multilingual correctness | P | P | P | P | P | P | P |
| [L14](07-feature-inventory.md#l14) Multilingual clarity, fluency and concision | P | P | P | P | P | P | P |
| [L15](07-feature-inventory.md#l15) Consistency across a document | — | P | P | — | — | — | — |
| [A01](07-feature-inventory.md#a01) Selected passage and paragraph rewrite controls | P | P | P | P | P | P | P |
| [A02](07-feature-inventory.md#a02) Custom revision, retry, insert, accept or copy | P | P | P | P | P | P | P |
| [A03](07-feature-inventory.md#a03) Multilingual paragraph rewrites | — | — | — | P | P | P | P |
| [A04](07-feature-inventory.md#a04) Translation and regional choices | P | P | P | P | P | P | P |
| [A05](07-feature-inventory.md#a05) Compose and insert a draft | P | P | P | P | P | P | P |
| [A06](07-feature-inventory.md#a06) Brainstorm, outline and contextual prompts | P | P | P | P | P | P | P |
| [A07](07-feature-inventory.md#a07) Suggested email replies | — | — | — | P | P | — | — |
| [A08](07-feature-inventory.md#a08) Desktop AI chat, summaries and feedback | P | P | P | P | P | P | P |
| [A09](07-feature-inventory.md#a09) Active-window context and attachment choice | P | P | P | P | P | P | P |
| [D01](07-feature-inventory.md#d01) Plagiarism scan and matched sources | N | N | N | N | N | N | N |
| [D03](07-feature-inventory.md#d03) AI-generated-text estimate | N | N | N | N | N | N | N |
| [D04](07-feature-inventory.md#d04) Start, pause and stop Authorship in Word | N | N | N | N | N | N | N |
| [T01](07-feature-inventory.md#t01) Personal snippets and shortcuts | P | — | — | P | P | P | P |
| [T05](07-feature-inventory.md#t05) Team style rules and explanations | — | — | — | P | P | P | P |
| [T06](07-feature-inventory.md#t06) Brand-tone alignment | — | — | — | P | P | P | P |
| [T07](07-feature-inventory.md#t07) Knowledge Share term cards | — | — | — | N | N | N | N |
| [E03](07-feature-inventory.md#e03) Group or organization app exclusions | P | — | — | P | P | P | P |

### Windows browsers and companion surfaces

| Feature | CH | ED | FF | GO | AD | CV |
|---|---|---|---|---|---|---|
| [W02](07-feature-inventory.md#w02) Managed silent deployment | — | — | — | — | T | — |
| [W03](07-feature-inventory.md#w03) Floating badge and issue count | P | P | P | — | — | — |
| [W04](07-feature-inventory.md#w04) Drag widget, remember anchor, collapse | P | P | P | — | — | — |
| [W05](07-feature-inventory.md#w05) Inline underlines and clickable targets | P | P | P | — | — | — |
| [W06](07-feature-inventory.md#w06) Review, explain, accept, dismiss and Undo | P | P | P | — | — | — |
| [W07](07-feature-inventory.md#w07) Review-all list and cursor-relative scope | T | T | P | — | — | — |
| [W09](07-feature-inventory.md#w09) Screen-edge tab and review panel | P | P | P | — | — | — |
| [W10](07-feature-inventory.md#w10) Keyboard commands and focus restoration | P | P | P | — | — | — |
| [W11](07-feature-inventory.md#w11) Screen reader review | P | P | P | — | — | — |
| [W12](07-feature-inventory.md#w12) Pause, block an app/site and unblock | T | T | P | — | — | — |
| [W13](07-feature-inventory.md#w13) Sensitive-field suppression | T | T | P | — | — | — |
| [W14](07-feature-inventory.md#w14) Motion, contrast and multiple displays | P | P | P | — | — | — |
| [L01](07-feature-inventory.md#l01) Spelling and ranked replacements | P | P | P | — | — | — |
| [L02](07-feature-inventory.md#l02) Grammar and agreement | P | P | P | — | — | — |
| [L03](07-feature-inventory.md#l03) Punctuation, casing and spacing | P | P | P | — | — | — |
| [L04](07-feature-inventory.md#l04) Clarity, concision and full-sentence edits | P | P | P | — | — | — |
| [L05](07-feature-inventory.md#l05) Engagement and vocabulary enhancements | P | P | P | — | — | — |
| [L06](07-feature-inventory.md#l06) Fluency and inclusive language | P | P | P | — | — | — |
| [L07](07-feature-inventory.md#l07) Tone detection and toggle | P | P | P | — | — | — |
| [L08](07-feature-inventory.md#l08) Delivery and tone rewrites | P | P | P | — | — | — |
| [L09](07-feature-inventory.md#l09) Strategic or impact suggestions | P | P | P | — | — | — |
| [L10](07-feature-inventory.md#l10) Personal dictionary | P | P | P | — | T | — |
| [L11](07-feature-inventory.md#l11) Five English dialects | P | P | P | — | — | — |
| [L12](07-feature-inventory.md#l12) Personal suggestion-category preferences | P | P | P | — | T | — |
| [L13](07-feature-inventory.md#l13) Automatic language detection and multilingual correctness | P | P | P | — | — | — |
| [L14](07-feature-inventory.md#l14) Multilingual clarity, fluency and concision | P | P | P | — | — | — |
| [L15](07-feature-inventory.md#l15) Consistency across a document | P | P | P | — | — | — |
| [A01](07-feature-inventory.md#a01) Selected passage and paragraph rewrite controls | P | P | P | — | — | — |
| [A02](07-feature-inventory.md#a02) Custom revision, retry, insert, accept or copy | P | P | P | — | — | — |
| [A03](07-feature-inventory.md#a03) Multilingual paragraph rewrites | P | P | P | — | — | — |
| [A04](07-feature-inventory.md#a04) Translation and regional choices | P | P | P | — | — | — |
| [A05](07-feature-inventory.md#a05) Compose and insert a draft | P | P | P | — | — | — |
| [A06](07-feature-inventory.md#a06) Brainstorm, outline and contextual prompts | P | P | P | — | — | — |
| [A07](07-feature-inventory.md#a07) Suggested email replies | P | P | P | — | — | — |
| [A08](07-feature-inventory.md#a08) Desktop AI chat, summaries and feedback | P | P | P | — | — | — |
| [A09](07-feature-inventory.md#a09) Active-window context and attachment choice | P | P | P | — | — | — |
| [A10](07-feature-inventory.md#a10) Personal voice profiles and voice rewrites | P | P | P | P | T | — |
| [A11](07-feature-inventory.md#a11) Usage allowances and service interruption | — | — | — | T | — | — |
| [D01](07-feature-inventory.md#d01) Plagiarism scan and matched sources | — | — | — | P | — | — |
| [D02](07-feature-inventory.md#d02) Copy citations for a source match | — | — | — | P | — | — |
| [D03](07-feature-inventory.md#d03) AI-generated-text estimate | — | — | — | P | — | — |
| [D08](07-feature-inventory.md#d08) Submit report for a Canvas assignment | — | — | — | — | — | T |
| [T01](07-feature-inventory.md#t01) Personal snippets and shortcuts | P | P | — | — | T | — |
| [T02](07-feature-inventory.md#t02) Shared snippet collections and groups | — | — | — | — | T | — |
| [T03](07-feature-inventory.md#t03) Advanced snippet form fields | P | P | — | — | T | — |
| [T04](07-feature-inventory.md#t04) Bulk snippet import | — | — | — | — | T | — |
| [T05](07-feature-inventory.md#t05) Team style rules and explanations | P | P | — | — | T | — |
| [T06](07-feature-inventory.md#t06) Brand-tone alignment | P | P | — | — | T | — |
| [T07](07-feature-inventory.md#t07) Knowledge Share term cards | P | — | — | — | — | — |
| [T08](07-feature-inventory.md#t08) Knowledge Share aliases, lists and admin edits | — | — | — | — | T | — |
| [T09](07-feature-inventory.md#t09) Progress and team analytics handoff | — | — | — | — | T | — |
| [E01](07-feature-inventory.md#e01) Managed Mode and organization sign-in | — | — | — | — | T | — |
| [E02](07-feature-inventory.md#e02) Available, managed or blocked client | — | — | — | — | T | — |
| [E03](07-feature-inventory.md#e03) Group or organization app exclusions | — | — | — | — | T | — |
| [E04](07-feature-inventory.md#e04) Domain restrictions and subdomains | T | T | P | — | T | — |
| [E05](07-feature-inventory.md#e05) DLP before remote checking | P | P | P | — | T | — |
| [E06](07-feature-inventory.md#e06) Confidential mode for labeled Word files | — | — | — | — | T | — |
| [E07](07-feature-inventory.md#e07) Feature and agent access by policy | — | — | — | T | T | — |
| [G01](07-feature-inventory.md#g01) Enable Go and select an agent | — | — | — | T | — | — |
| [G02](07-feature-inventory.md#g02) Upload, drag or paste attachments | — | — | — | T | — | — |
| [G03](07-feature-inventory.md#g03) Recent tasks, background work and approvals | — | — | — | T | — | — |
| [G04](07-feature-inventory.md#g04) Humanizer and saved voices | — | — | — | T | — | — |
| [G05](07-feature-inventory.md#g05) Paraphraser styles and per-change review | — | — | — | T | — | — |
| [G06](07-feature-inventory.md#g06) Reader Reactions | — | — | — | T | — | — |
| [G07](07-feature-inventory.md#g07) Résumé Builder | — | — | — | T | — | — |
| [G08](07-feature-inventory.md#g08) Knowledge Checker and cited evidence | — | — | — | T | — | — |
| [G09](07-feature-inventory.md#g09) Connector retrieval and confirmed external actions | — | — | — | T | T | — |
| [G10](07-feature-inventory.md#g10) Agent Store and custom agents | — | — | — | T | T | — |
| [G11](07-feature-inventory.md#g11) Scheduled and event-driven routines | — | — | — | T | T | — |
| [G12](07-feature-inventory.md#g12) Proactive cues and email labeling | P | P | — | T | — | — |

## Record the two observations

For a parity claim first observe the named workflow in the reference Windows product on the relevant tier. Then repeat with your app on the same fixture and comparable host version. Record unsupported, failed, blocked by account access, and untested as distinct outcomes. A product gap discovered by a probe stays open until it is resolved or published as a limitation.

| Feature / host | Windows build, CPU, host version and field | Account / policy / integration mode | Reference result | Our build / result | Evidence, date, owner |
|---|---|---|---|---|---|
| W06 / WD | Enter Windows and Word versions, body or other field | Enter plan and add-in state | Pending | Pending | — |
| W06 / ON | Enter Windows and new Outlook versions, popped-out reply | Enter plan and native/companion mode | Pending | Pending | — |

Start with W03, W05 and W06 in one real editor, then repeat in Word, classic Outlook and new Outlook. Test formatting, stale text, Undo and foreground focus before enabling advanced rewrites. Run the [release tests](06-testing-and-release.md) per supported OS build and CPU architecture.
