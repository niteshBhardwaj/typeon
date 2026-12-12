# Architecture

## Architecture Analysis

### System Overview

TypeOn combines a shared Rust analysis core with host-specific inputs and actions. Windows calls a native library. The browser, Word and the Google Docs sidebar package the same checker as Wasm. The desktop and Word surfaces can use optional services for account and document features.

### Architectural Style

A local-first core with separate host adapters. The checker analyzes a snapshot and returns a revision and position-bounded suggestions. The adapter retains host identity, opt-in, sensitivity checks and permission to change an editor.

### Component Relationships

```mermaid
flowchart LR
    Desktop["Windows desktop"] --> Native["Native checker bridge"]
    Browser["Browser companion"] --> Wasm["Wasm checker bridge"]
    Word["Word add-in"] --> Wasm
    Docs["Google Docs add-in"] --> Wasm
    Native --> Core["Rust checker"]
    Wasm --> Core
    Desktop --> Account["Account service"]
    Word --> NodeServices["Word support services"]
```

Windows reaches the checker through the native bridge. The three editor add-ins reach it through Wasm. The account and Word support services serve separate opt-in or provisioned features.

### Data Flow

The browser validates the origin, policy and active field before reading text. It captures the focused line with its DOM runs and, on Gmail, the explicit draft scope. The content script retains the DOM nodes and draft identity. It sends bounded, policy-masked text and a revision to the extension background. A matching reply is validated against the current snapshot before the content script adds a badge or highlight.

### Key Design Decisions

- Keep advice and application separate so native edit rules can differ across hosts.
- Keep browser DOM identities local to the tab and verify revision plus current scope before applying an action.
- Require a fresh user action before reading a Gmail draft. Retain the existing per-host fallbacks when edits are unavailable.

### Improvement Opportunities

The Gmail action can build on the existing browser review card, native range and local checker. The change needs a way to revalidate the explicit draft when the extension selects a target, and proof that the supported editor retains formatting and its Undo history.

## Interaction Diagrams

```mermaid
sequenceDiagram
    actor Writer
    participant Tab as Browser content script
    participant Worker as Extension background
    participant Core as Packaged Wasm checker
    Writer->>Tab: Check draft
    Tab->>Tab: Validate and capture current draft line
    Tab->>Worker: Send masked text and revision
    Worker->>Core: Analyze approved snapshot
    Core-->>Worker: Return suggestions and revision
    Worker-->>Tab: Reply
    Tab->>Tab: Revalidate draft, policy and current snapshot
    Tab-->>Writer: Show review and Copy
```

On Gmail, a writer asks to check an eligible draft. The content script verifies the compose scope, sends masked text through the local extension worker, rechecks the current draft after analysis and presents a copyable suggestion.
