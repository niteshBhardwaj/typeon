# Component Inventory

## Windows Desktop

The tray, proofreading workspace, review surface and account-backed clients. It composes the Focus, Badge and Engine projects.

## Windows Focus and Overlays

Focus recognizes eligible windows and fields and guards native selections and edits. Badge references Focus to draw overlay indicators for qualified targets.

## Browser Companion

Manifest V3 extension for per-origin review. It registers a top-frame content script and calls the packaged Wasm Checker Adapter through extension messaging.

## Wasm Checker Adapter

Shared JavaScript loader in `apps/word/checker.mjs`. It checks interface version, manages Wasm buffers and handles, and marshals JSON requests and results.

## Rust Checker

Rule and language processing in `engine/crates/checker/`. The checker emits structured suggestions, original substrings and positions.

## Checker FFI

Rust `cdylib` over the checker. It supplies the C ABI and Wasm entry points. The C ABI header declares the native status codes, input lifetime and output ownership.

## Word Add-in

Office.js task pane and Word range adapter, plus a local HTTPS development server. It uses the shared checker and optional Word support services.

## Google Docs Add-in

Apps Script menu and selection bridge, a Wasm-backed review sidebar and a separate optional Chrome/Edge extension for paired native edits.

## Shared Preferences

Cross-project C# models and utilities for account preferences, managed policy, drafts, writing tools and related operations.

## Preferences Service

ASP.NET Core service that uses Shared Preferences. It serves account-scoped state, writing features and optional provider calls.

## Word Support Services

Node modules for authorized corpora and citations, Authorship report sharing and optional local AI-text estimation. The Word server wires configured features.

## Test and Release Tools

Windows fixture editor, MSTest suite, independent Rust and Node suites, QA scripts and signed-release tooling. The test fixtures include agreement, policy and host behavior cases.
