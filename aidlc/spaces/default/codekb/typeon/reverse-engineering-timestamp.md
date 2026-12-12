# Reverse Engineering Timestamp

## Run Record

- Date: 2026-12-08
- Commit: db8a78cd967f750f81c1c829b10f615253c24e22

## Scope of Analysis

```yaml
scope_version: 1
kind: partial
intent: typeon-implementation
fingerprint: 037fc1d0985d86d90d90e984963b23eb0d57c3f8
analyzed:
  paths:
    - apps/browser/
    - apps/word/checker.mjs
    - engine/crates/checker-ffi/include/writing_engine.h
  components:
    - Browser Companion
    - Wasm Checker Adapter
    - Checker FFI
shallow:
  paths:
    - apps/windows/
    - apps/word/
    - apps/google-docs/
    - engine/
    - services/
    - shared/
    - fixtures/
    - docs/desktop-build-plan/
    - START-HERE.md
```
