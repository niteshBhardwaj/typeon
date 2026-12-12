# Build and Test Results

| Check | Result |
| --- | --- |
| `apps/browser/build.ps1 -Offline` | Exit 0. Chromium and Firefox outputs contain the extension manifest, scripts, and Wasm checker. |
| Windows x64 Release build with `--no-restore` | Exit 0, zero warnings and zero errors. |
| Windows x64 Release tests with `--no-build --no-restore` | 270 passed, 0 failed, 0 skipped. |
| Cargo workspace tests with `--locked` | 18 passed, 0 failed, 0 ignored. |
| `node --test apps/browser/policy.test.mjs` | 21 passed, 0 failed, 0 skipped. |
| Node test suite over 15 tracked or unignored `*.test.mjs` files | 96 passed, 0 failed, 0 skipped, including the 21 focused tests. |
| Isolated Chrome 158.0.8127.108 using the built TypeOn scripts | Passed. A trusted Check draft action analyzed the synthetic body once. The selected second occurrence changed to `were` inside its bold run. One Ctrl+Z restored the original markup. The confidential-mode race dispatched no edit, and a rejected command kept Copy usable until the caret moved. |
| `git diff --check` over the three changed browser files | Exit 0. |

See the [target verification matrix](build-and-test-summary.md#target-verification-matrix) for per-requirement evidence. Code coverage was not measured because this change has no numeric coverage target.

## Open acceptance check

FR3 is unverified in live Gmail. The shared browser has no authorized disposable Gmail test profile. Code changes cannot provide that access. With an authorized profile and this local bundle, the check needs one unsent synthetic draft and should take about 10 minutes. It requires no software purchase or deployment.

The owner chose to carry the open live acceptance check to the Build and Test review. FR3 retains its unverified verdict.
