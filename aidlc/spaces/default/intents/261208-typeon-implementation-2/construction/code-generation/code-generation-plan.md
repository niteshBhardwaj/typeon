# TypeOn Gmail Correction Implementation Plan

## Summary

- Builds: One-click Accept for eligible Gmail draft corrections.
- Touches: `apps/browser/policy.js`, `apps/browser/content.js`, and `apps/browser/policy.test.mjs`.
- Tests: Focused policy and content-script tests for replacement, invalidation, request scope, and existing host behavior, plus the existing browser suite.

## Implementation steps

- [x] Step 1. Verify the existing Node test runner configuration and record the focused command. The browser package uses `apps/browser/build.ps1` and the tests use `node:test` without added dependencies.
- [x] Step 2. Extend the native-range policy in `apps/browser/policy.js` to permit a reviewed Gmail text run. Retain the existing format, link, replacement text, and host checks. Applies to FR1, FR2, NFR1, and NFR2.
- [x] Step 3. Update the Gmail operation in `apps/browser/content.js` to carry the explicit review scope through the pre-edit and restoration checks. Apply an eligible replacement once through the existing editor command. Give the existing Accept button a stable test selector. Applies to FR1, FR2, FR3, and NFR1.
- [x] Step 4. Update and extend `apps/browser/policy.test.mjs` after implementation. Exercise a repeated occurrence after emoji, formatting boundaries and copy fallback, stale and protected drafts, one native command without another check, and preservation of generic and Slack behavior. Use the existing runner and run the focused suite. Covers FR1–FR3 and NFR1–NFR2. Real Gmail Undo is verified separately from mocked native command dispatch.
- [x] Step 5. Check the source diff and record implementation and verification results, including any pending live Gmail acceptance.

## Change impact

The browser content script is the only consumer of the edited native range path. The change shares the existing editor selection and command, and it stays within the currently recognized compose scope. The test suite covers the generic browser path and the Gmail and Slack host policies. The packaged Wasm checker and host integration contracts require no changes.

## Testing Contract

```json
{
  "version": 1,
  "methodology": "test-after",
  "source": "org",
  "ordering": "implement each applicable testable layer, then write and run that layer's tests.",
  "scope": "express",
  "test_strategy": "minimal",
  "project_type": "brownfield",
  "applicable_notes": [
    {
      "layer": "org",
      "text": "We treat tests as a first-class deliverable in every Bolt. The specific\nmethodology (TDD, BDD, ATDD, or classic test-after) is affirmed at\npractices-discovery and recorded in `team.md` under this heading with explicit\n`Methodology` and `Ordering` fields; Code Generation resolves those fields\nindependently from coverage, tooling, and scope notes.\n\nWhen no posture has been affirmed, our default per scope is:\n- **Methodology**: test-after\n- **Ordering**: implement each applicable testable layer, then write and run\n  that layer's tests.\n- `mvp`, `enterprise`, `feature`, `infra` add an 80% line-coverage\n  floor and CI execution before merge.\n- `bugfix`, `security-patch` add a targeted regression for the specific\n  bug/vulnerability and require the existing suite to remain green.\n- `express` uses the Minimal strategy: requirement-driven unit tests (one per\n  requirement, with a happy-path floor per component); existing tests remain\n  green.\n- `poc`, `refactor`, `workshop`, `classic` add no extra new-test floor and require the\n  existing suite to remain green.\n\nThe active `Test Strategy` still applies in every scope and determines test\nvolume/types. Scope floors are additive; they never reduce or replace the\nselected strategy.\n\nBuild and Test verifies defined coverage floors and affirmed quality targets;\nthey may not be weakened to make a step pass.\n\nAffirm a stricter posture in `team.md` if the team commits to one."
    }
  ],
  "obligations": {
    "strategy": "minimal",
    "strategy_volume": [
      "One verifiable test per requirement at the narrowest effective level.",
      "At least one happy-path unit test per component.",
      "Unit tests are the default; a bugfix/security scope floor may require an integration or E2E regression when that is the narrowest level that reproduces the defect."
    ],
    "scope_floor": [
      "Keep the existing test suite green.",
      "This scope adds no extra new-test floor beyond the selected test strategy."
    ],
    "combination_rule": "Apply every selected-strategy obligation and every scope-floor obligation; neither replaces the other, and a targeted scope regression may add the narrowest necessary test type beyond the strategy default."
  },
  "plan_profile": {
    "methodology": "test-after",
    "runner_step": "Verify the existing test runner/configuration and record the exact unit-scoped command.",
    "runner_ready_before_first_test": true,
    "testable_layers": [
      "Data model / database behavior",
      "Repository / data access",
      "Business logic",
      "API / endpoint",
      "Frontend behavior"
    ],
    "steps": [
      "Project structure and production configuration skeleton.",
      "Verify the existing test runner/configuration and record the exact unit-scoped command.",
      "Data model / database behavior - implement.",
      "Data model / database behavior - write and run its tests after implementation.",
      "Repository / data access - implement.",
      "Repository / data access - write and run its tests after implementation.",
      "Business logic - implement.",
      "Business logic - write and run its tests after implementation.",
      "API / endpoint - implement.",
      "API / endpoint - write and run its tests after implementation.",
      "Frontend behavior - implement.",
      "Frontend behavior - write and run its tests after implementation.",
      "Environment/build configuration.",
      "Documentation and traceability."
    ]
  },
  "input_sha256": "sha256:cff7d75ead70300a3346098ff62caa3129571437ff17d6c28091c2ae9e854e86",
  "contract_sha256": "sha256:8dc162b647d4a0393008077356256bc796702bc876b60dcef87cbd9e02362c9f"
}
```
