# Business Overview

TypeOn is a writing assistant for proofreading and revising text in Windows and supported editing hosts. It supplies spelling, grammar and other local suggestions from a shared Rust checker. Host adapters expose those results in the current editor and apply eligible corrections with the host's own edit mechanism.

| Surface | Existing workflow |
| --- | --- |
| Windows | Tray and inline review, a standalone proofreading workspace, saved drafts, templates and optional account-backed writing and sharing features. |
| Browser | Opt-in checking of the focused line or paragraph. Generic rich-text editors expose eligible native replacements. Gmail offers an explicit draft check and Copy, and Slack offers scoped compose review and Copy. |
| Word and Google Docs | Host-specific review and range navigation with eligible correction routes and manual fallbacks. Word includes optional organization and document workflows. |
| Account services | Provisioned preferences and policies, collaborative drafts and snippets, optional generation, document reports, and specialized Word review features. |

The project documents additional editable host surfaces and live host verification as open work. A first implementation candidate is a single native correction in an eligible Gmail draft. The choice still requires approval. The evidence for that slice and its boundaries is in [Code Quality Assessment](code-quality-assessment.md).
