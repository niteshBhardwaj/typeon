# TypeOn production delivery

## Release decision and scope

> HOLD PUBLIC RELEASE. The Windows x64 app is suitable for controlled QA. The current build lacks production signatures, and the clean-machine and real editor acceptance checks remain open.

This is the operator runbook for the unpackaged WinUI 3 desktop application. Start with the [readiness register](production-readiness.md). The baseline is product commit `364b506` and browser verification commit `dbaf851`, reviewed on 25 December 2026. Release engineering must select a new immutable source revision and an approved, unused version for the actual release.

### Decide what customers will receive

The recommended first channel is a small, managed Windows x64 pilot. Use local proofreading, the writing desk, tray, and explicit review in tested editors. This proposal does not authorize publication. The current scripts support managed file deployment. A downloadable consumer installer, automatic updates and Store distribution each need their own delivery plan.

| Decision | Accountable role | Required evidence |
| --- | --- | --- |
| Product scope | Product owner | Named Windows builds, editors, locales, features, exclusions and public claims |
| Build identity | Release engineer | Full commit, version, dependency inventory, reproducible build log and artifact hashes |
| Trust and data | Security and privacy leads | Production signer identities, approved endpoints, notices, redaction and exclusion tests |
| User experience | QA lead | Final signed package on clean Windows, host matrix, accessibility and recovery evidence |
| Launch | Release owner and support | Pilot report, named on-call contact, pause method and a tested fallback |

### Make the boundary enforceable

The kit named `TypeOn-Offline-QA-364b506.zip` contains test controls and an editor. Keep it internal. Never distribute the development launchers or a test-signed installation as the customer product.

Browser extensions, Word, Google Docs, hosted accounts, remote AI and sharing are separate release decisions. If a risky function is reachable in the proposed build, either pass its gate or enforce its exclusion and test that exclusion. Hiding a menu or omitting a feature from release notes does not disable it.

### Order of work

Freeze scope and source. Build a fresh candidate. Test two copies for QA and recovery. Sign the customer files. Verify and test the final bytes on clean systems. Pilot, observe and promote the same artifact. Any changed byte requires a new inventory and repeat verification.

## Freeze the source and build inputs

Run command blocks from the repository root in one 64-bit PowerShell 7 session on a Windows x64 build host. Use an isolated checkout. Preserve user drafts and close TypeOn normally before interactive tests. Closing its main window leaves it in the tray.

### Record a release identity

The release owner supplies `TYPEON_RELEASE_VERSION` as three numeric components and `TYPEON_RELEASE_COMMIT` as 40 hexadecimal characters. Use a clean, reviewed revision. Never reuse a previously distributed version for different bytes.

```powershell
$ErrorActionPreference = 'Stop'
function Assert-Exit([string]$step) {
    if ($LASTEXITCODE -ne 0) { throw "$step failed ($LASTEXITCODE)" }
}
$v = $env:TYPEON_RELEASE_VERSION
$commit = git rev-parse HEAD
Assert-Exit 'Resolve commit'
$dirty = git status --porcelain
Assert-Exit 'Read status'
if ($dirty -or $commit -ne $env:TYPEON_RELEASE_COMMIT) {
    throw 'Use a clean checkout at the approved commit.'
}
if ($v -notmatch '^\d+\.\d+\.\d+$' -or ([version]$v).ToString() -ne $v) {
    throw 'Use a canonical major.minor.patch version.'
}
$ops = (Resolve-Path 'apps/windows/deployment').Path
$out = [IO.Path]::GetFullPath("evidence/build/ship-$v")
if (Test-Path $out) { throw 'Choose a fresh output location.' }
New-Item -ItemType Directory $out | Out-Null
$env:CARGO_NET_OFFLINE = 'true'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
```

### Prepare a controlled builder

Install Git for Windows, the .NET 10 SDK, Rust MSVC x64, Visual C++ x64 tools, Windows SDK and PowerShell 7. Use an x64 developer shell with the linker and SDK libraries on its path. Node 24 and Rust's Wasm target are needed for parity checks. Capture `dotnet --info`, `rustc -Vv`, `cargo -V`, Node and Windows build numbers.

Restore the approved package cache on a controlled connected worker first. Review package provenance, licenses, vulnerabilities and the software bill of materials there. Preserve Cargo.lock, the NuGet resolution and runtime packs. The historical SDK 10.0.405, .NET runtime 10.0.16 and rustc 1.100.1 describe the tested system only. Requalify changes. See [build prerequisites](../../../../../../../START-HERE.md).

## Build and test the application

### Run the development regression suite

```powershell
.\Build-TypeOn.cmd --check
Assert-Exit 'Prerequisites'
.\Build-TypeOn.cmd --offline
Assert-Exit 'Release build'
dotnet test apps/windows/WritingAssistant.Tests -c Release --no-build --no-restore
Assert-Exit 'Windows tests'
cargo test --workspace --locked --offline --manifest-path engine/Cargo.toml
Assert-Exit 'Rust workspace'
cargo build --manifest-path engine/Cargo.toml -p checker-ffi --release `
    --target wasm32-unknown-unknown --locked --offline
Assert-Exit 'Build Wasm'
cargo test --manifest-path engine/Cargo.toml -p checker-ffi --offline --locked `
    --lib tests::matches_release_wasm -- --exact --ignored --nocapture
Assert-Exit 'Native and Wasm parity'
```

The offline launcher assumes the solution was previously restored. Run the exact filtered Node suite in [local checks](../../../../../../../apps/qa/README.md) with its network guard. Save logs and compare the executed test inventory with the approved baseline. Stop on a failure, unexplained skip, missing test binary or new warning. Resolve defects before creating distribution bytes.

### Publish two separate self-contained trees

```powershell
$cache = New-Item -ItemType Directory "$out/offline"
$art = "$out/artifacts"
foreach ($name in 'WritingAssistant','WritingAssistant.TestEditor') {
    $project = "apps/windows/$name/$name.csproj"
    $dest = if ($name -eq 'WritingAssistant') { "$out/app" } else { "$out/editor" }
    dotnet restore $project --artifacts-path $art -r win-x64 `
        -p:SelfContained=true -p:NuGetAudit=false --source $cache.FullName
    Assert-Exit "Restore $name"
    dotnet publish $project --no-restore --artifacts-path $art -c Release `
        -r win-x64 --self-contained true -p:Version=$v `
        -p:SourceRevisionId=$commit -o $dest
    Assert-Exit "Publish $name"
}
& "$ops/Test-TypeOnEngine.ps1" -Payload "$out/app"
```

The empty source makes a missing dependency fail locally. Disabling the online NuGet audit during this step requires a separate dependency review. The [self-contained publish](https://learn.microsoft.com/en-us/dotnet/core/deploying/) includes the runtime. Schedule application rebuilds when the embedded runtime needs servicing.

## Qualify the unsigned build

Use only disposable profiles and synthetic text. Run desktop scenarios serially on an unlocked session. Never let one suite type into another. Keep the ordinary tray application closed. Do not use a real mailbox, chat, customer draft or provider credential.

### Run the portable and deployment rehearsals

Before running this block, set `$previous` to the absolute path of a retained, approved prior publish. The driver makes temporary signed copies and installs under its output folder. For a first release without a predecessor, omit that parameter, label the result a single-build rehearsal and test clean removal and recovery separately.

```powershell
& "$ops/New-TypeOnSmokeKit.ps1" -PublishedPayload "$out/app" `
    -PublishedTestEditor "$out/editor" -OutputDirectory "$out/qa"
powershell.exe -NoProfile -NonInteractive -File "$out/qa/Kit/Test-TypeOnSmokeKit.ps1"
Assert-Exit 'Desktop smoke'
& "$ops/Test-TypeOnNativeFailures.ps1" -PublishedPayload "$out/app" `
    -OutputDirectory "$out/native-negative"
& "$ops/Test-TypeOnDeployment.ps1" -PublishedPayload "$out/app" `
    -PreviousPublishedPayload $previous -OutputDirectory "$out/continuity"
```

### Evidence to keep

| Test | Required outcome |
| --- | --- |
| Packaged desktop | Tray and icons, startup, model switch without network, local Rust, versions, light and dark, Fix, Undo, offline Ask and More pass |
| Import validation | Original passes. Four wrong binaries and two missing dependencies fail. Restored copy passes |
| Continuity | Eight passing deployment steps. With a prior build, Create, Upgrade and Recover show correct product hashes, exact draft text, saved versions and settings |
| Selection | Check exact target after emoji, neighboring field, stale text, timeout, cancellation, second rephrase, late reply, one edit and one Undo |

Run the [popup probes](../../../../../../../apps/windows/qa/README.md) against a separate QA fixture. Use the [hardware kit](../../../../../../../apps/windows/deployment/QA-README.txt) on available devices. Separate simulated input from actual Windows paste. Capture sanitized pass/fail logs, the test OS and host versions. Do not copy trace files into the customer bundle.

The QA certificate lasts one day. Its thumbprint and the driver's 1.0.0 and 1.1.0 labels have no authority for public release.

## Prepare and sign the customer package

### Separate release files from diagnostics

```powershell
$bundle = New-Item -ItemType Directory "$out/bundle"
$scripts = New-Item -ItemType Directory "$bundle/scripts"
$symbols = New-Item -ItemType Directory "$out/symbols"
$payload = "$bundle/payload"
Copy-Item -LiteralPath "$out/app" -Destination $payload -Recurse
Get-ChildItem -LiteralPath $payload -File -Filter '*.pdb' |
    ForEach-Object { Move-Item -LiteralPath $_.FullName -Destination $symbols }
Copy-Item -LiteralPath "$ops/Deploy-TypeOn.ps1","$ops/ReleaseManifest.ps1" `
    -Destination $scripts
```

Archive symbols privately by version and commit. Compare every remaining path against an approved inventory. Retain required third-party licenses, notices and native dependencies. Exclude the test editor, QA harness, account data, traces, keys, build cache and local profiles. Review crash dumps as sensitive data.

### Sign in the correct order

1. **Obtain trust inputs independently.** Security supplies the SHA-256 fingerprint of the approved Windows code signer and the fingerprint of the CMS manifest signer. They may be different. Store each in protected deployment configuration. Do not derive approval from anything inside the downloaded bundle.
2. **Sign the seven product files.** Use the approved signing service for `WritingAssistant.exe`, `WritingAssistant.dll`, `WritingAssistant.Engine.dll`, `WritingAssistant.Focus.dll`, `WritingAssistant.Badge.dll`, `TypeOn.Preferences.dll` and `writing_engine.dll`. Leave vendor signatures intact. Use SHA-256 and a trusted timestamp. Treat signing warnings as failures.
3. **Sign both copied PowerShell scripts** with the approved code signer using the organization's timestamped Authenticode process. Verify both on a representative target under the actual execution policy. Do not bypass that policy.
4. **Create the CMS manifest last** using the approved certificate object in the signing session. The existing generator needs access to its private-key operation. Verify that your provider supports this. Never export the key into the package, logs or source tree.

```powershell
& "$ops/New-TypeOnReleaseManifest.ps1" -Payload $payload -Version $v `
    -SigningCertificate $releaseSigner
```

Use [Microsoft's signing guidance](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options) and [SignTool](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool) for your signing provider. A Windows timestamp does not extend the separate CMS validity check in TypeOn.

## Verify the final bytes and distribute

### Run the artifact check

The release engineer runs this from the trusted checkout. Security supplies `$manifestPin` and `$codePin` independently as 64 hexadecimal characters each. Run on a verifier with the organization's Windows trust configuration. These commands write the report outside the bundle.

```powershell
pwsh -NoProfile -File "$ops/Test-TypeOnProduction.ps1" `
    -Payload $payload -DeploymentScripts $scripts.FullName `
    -Version $v -SourceCommit $commit `
    -PublisherCertificateSha256 $manifestPin -CodeSignerSha256 $codePin `
    > "$out/production-check.json"
Assert-Exit 'Production package'
$report = Get-Content "$out/production-check.json" -Raw | ConvertFrom-Json
if ($report.artifactChecksPassed -ne $true) { throw 'Hold release.' }
```

The [preflight](../../../../../../../apps/windows/deployment/Test-TypeOnProduction.ps1) checks self-contained assets, native imports, selected unwanted files, product version with full source revision, pinned manifest inventory, seven Windows product signatures and a separate directory containing only the two signed installer scripts. An error, missing report or failed check stops distribution. The script is read-only with respect to the candidate.

### Protect the handoff

- Publish only the verified `payload` and `scripts` directories through the approved artifact channel. Keep their names and relative structure. The CMS inventory covers the payload, so independently authenticate the wrapper, scripts and version information.
- Generate the final archive once. Store its SHA-256, the source commit, version, two certificate fingerprints, test report, SBOM and approver identities in the release record. Compare the downloaded archive to the trusted hash, extract to an empty directory and repeat the artifact check there.
- Validate the final package on a clean standard-user machine. Verify publisher prompts, application identity and trust using the target's policy. Confirm startup with no SDK, Git, Rust, development profile or network. Exercise both approved install scopes and rollback. A smoke test built from unsigned files cannot substitute for this test.
- Do not rebuild for the next rollout group. Promote only the same verified archive hash. If signing or packaging changes any input, repeat the affected checks and issue a new artifact identity.

A passing report covers the artifact only. Security still reviews vendor files, secrets, update delivery and provider policy. QA and product owners sign off on customer workflows. See [Windows signature inspection](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.security/get-authenticodesignature).

## Install, verify and remove

Run on a target only after approving the package and verifying both scripts. Start in the extracted bundle directory in 64-bit PowerShell. Obtain `$v` and `$manifestPin` from the authenticated release record. Check each native exit code explicitly.

| Scope | Execution identity | Expected executable |
| --- | --- | --- |
| User | Signed-in user | `%LOCALAPPDATA%\Programs\TypeOn\WritingAssistant.exe` |
| Machine | Elevated deployment service or administrator | `%ProgramFiles%\TypeOn\WritingAssistant.exe` |

### Install or upgrade

Save drafts, then choose Quit from the notification icon. Confirm no other user session holds the machine installation open. Prefer one scope per device. Replace User with Machine only for the authorized elevated rollout.

```powershell
$scope = 'User'
$deploy = (Resolve-Path './scripts/Deploy-TypeOn.ps1').Path
$app = (Resolve-Path './payload').Path
powershell.exe -NoProfile -NonInteractive -File $deploy -Action Install `
    -Scope $scope -Payload $app -Version $v `
    -PublisherCertificateSha256 $manifestPin
if ($LASTEXITCODE -ne 0) { throw 'Install failed. Stop the rollout.' }
powershell.exe -NoProfile -NonInteractive -File $deploy -Action Detect `
    -Scope $scope -Version $v -PublisherCertificateSha256 $manifestPin
if ($LASTEXITCODE -ne 0) { throw 'Detection failed. Quarantine this build.' }
```

Detect checks a minimum version. Compare the reported version to the intended exact version before promotion. Unpinned detection is structural only. Launch the installed EXE as the standard user. Verify tray, reopen, correction, Undo, an excluded field and restart persistence. Record the installed path and version. The script installs a directory. Verify the launch entry, shortcuts, startup choice and removal experience separately.

### Planned removal

```powershell
powershell.exe -NoProfile -NonInteractive -File $deploy -Action Uninstall `
    -Scope $scope
if ($LASTEXITCODE -ne 0) { throw 'Removal failed. Inspect file locks.' }
```

Verify that the directory is gone. Keep user preferences, drafts and central policy intact. Handle a separate data-erasure request through an approved process. Never remove a profile as a routine repair.

## Pilot, monitor and recover

### Proposed rollout policy

These are suggested thresholds for approval. TypeOn does not collect these metrics automatically. Assign a named release lead and support contact before the pilot.

| Stage | Minimum observation | Advance when |
| --- | --- | --- |
| Internal QA | Two clean machines across the supported OS range | Exact package installs, launches, repairs and rolls back. No open blocker |
| Invited pilot | 10 users for 48 hours | Every participant can opt out. At least 50 reviewed edits, zero wrong-target edits, all failed starts explained |
| Limited release | 10% of intended population for 72 hours | At least 100 recorded starts, 99% successful or better, zero unresolved critical failures |
| General release | Review at 24 hours and 7 days | Same artifact hash, staffed support and prior signed package still available |

Count a launch as successful only when the tray and workspace respond. Record attempts and failures. If the sample is too small, extend the stage. Use consented aggregate counts or a manual pilot log. Keep draft content, selected words, credentials, clipboard data, URLs and attachments out of telemetry.

### Stop and recover

1. Freeze promotion immediately for an unexpected send, wrong target, lost draft, unexplained clipboard overwrite, invalid signature or widespread startup failure. Record version, OS, host version, error category and time. Notify security for a possible data incident.
2. Reproduce using synthetic text. For a damaged same-version installation, retry Install from the verified package and repeat pinned Detect. For file locks, close normally and reschedule. Never remove the installation marker to force an update.
3. For regression rollback, check the previous package, its still-valid CMS certificate, pin and data compatibility first. Save drafts and take an approved recoverable backup. Run the removal block, switch to the prior verified bundle, reset `$deploy`, `$app`, `$v` and `$manifestPin`, then run Install and Detect again. Direct downgrade is rejected.
4. Reopen the workspace, verify version history, exclusions, local checking, Undo and startup. If data cannot be read, preserve it, stop retries and escalate. For a first release without a prior package, keep the product removed until a corrected build is approved.

### Release record

Capture the release ID, hash, scope, OS and editor matrix, approvals, evidence, known limitations, stop decision, fallback ID, timestamps and outcome. Track certificate expiry ahead of the rollback window. Schedule dependency servicing and a post-release review. The [deployment reference](../../../../../../../apps/windows/deployment/README.md) covers the installer and managed policies.
