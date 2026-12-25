# Deploy TypeOn on Windows

Read the [production runbook](../../../aidlc/spaces/default/intents/261208-typeon-implementation-2/construction/code-generation/production-delivery.md) and [release gates](../../../aidlc/spaces/default/intents/261208-typeon-implementation-2/construction/code-generation/production-readiness.md) before distributing a build. Run [Test-TypeOnProduction.ps1](Test-TypeOnProduction.ps1) from a trusted checkout with PowerShell 7 on Windows x64. It inspects the candidate without installing it. Missing trust inputs fail the check. The example version numbers below are illustrative.

Publish the self-contained x64 app. Sign the Windows release binaries before creating the manifest so that their final bytes are covered. Ship `Deploy-TypeOn.ps1` with `ReleaseManifest.ps1`, and authenticate both scripts through the distribution channel.

```powershell
dotnet publish apps/windows/WritingAssistant/WritingAssistant.csproj -c Release -r win-x64 --self-contained true --artifacts-path ./evidence/build/release-artifacts -o ./payload
```

The separate artifacts directory keeps the self-contained restore apart from the developer build. With the x64 .NET runtime packs and application dependencies already cached, the following commands use only local sources. Use a new output directory for each release. Run from the repository root with the same SDK and Rust toolchain used for the developer build.

```powershell
$env:CARGO_NET_OFFLINE = 'true'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = 'true'
$project = 'apps/windows/WritingAssistant/WritingAssistant.csproj'
$artifacts = './evidence/build/release-artifacts'
$local = New-Item -ItemType Directory -Force './evidence/build/offline-source'
dotnet restore $project --artifacts-path $artifacts -r win-x64 -p:SelfContained=true -p:NuGetAudit=false --source $local.FullName
if ($LASTEXITCODE) { throw 'Missing local dependencies or failed restore.' }
dotnet publish $project --no-restore --artifacts-path $artifacts -c Release -r win-x64 --self-contained true -o ./payload
```

Signing, installation and detection all check the self-contained .NET desktop runtime, application assemblies, compiled XAML, both WinUI theme dictionaries, accessibility client and bundled notices. A missing or empty required file fails the check. Detection also checks the XBF headers and runtime configuration. To repair an incomplete installation, install the same approved version again. The installer verifies the publisher and the signed inventory before replacing any files.

On the signing machine, pass the code-signing certificate with its private key available through the approved signing provider. The script creates an embedded CMS signature in `payload/TypeOn.release.p7m` that binds the release version to the SHA-256 inventory of every payload file.

```powershell
.\New-TypeOnReleaseManifest.ps1 -Payload .\payload -Version 0.2.0 -SigningCertificate $releaseSigner
```

Provision `$approvedPublisherSha256` in trusted deployment configuration using the exact certificate’s SHA-256 fingerprint. Obtain that value independently of the downloaded payload. Approve a new fingerprint explicitly when rotating the certificate. Manifest verification uses that fingerprint as its trust anchor. Public distribution also requires Windows-trusted signing for the release. [Windows code-signing options](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/code-signing-options)

Run the following in 64-bit PowerShell. Use the system context for `-Scope Machine` or the signed-in user’s context for `-Scope User`. Repeat the commands with the scope used for the initial install. Intune Custom detection expects exit code 0 and a line of standard output on detection. Configure a Script Installer application with the same scope and minimum version in Configuration Manager. [Intune Win32 deployment](https://learn.microsoft.com/en-us/intune/app-management/deployment/add-win32) · [Configuration Manager uninstall](https://learn.microsoft.com/en-us/intune/configmgr/apps/deploy-use/uninstall-applications)

```powershell
powershell.exe -NoProfile -NonInteractive -File .\Deploy-TypeOn.ps1 -Scope Machine -Action Install -Payload .\payload -Version 0.2.0 -PublisherCertificateSha256 $approvedPublisherSha256
powershell.exe -NoProfile -NonInteractive -File .\Deploy-TypeOn.ps1 -Scope Machine -Action Detect -Version 0.2.0
powershell.exe -NoProfile -NonInteractive -File .\Deploy-TypeOn.ps1 -Scope Machine -Action Uninstall
```

Launch `WritingAssistant.exe` in `%ProgramFiles%\TypeOn` for the machine install or `%LOCALAPPDATA%\Programs\TypeOn` for the user install. An optional absolute `-UserProgramsDirectory` lets you exercise the user deployment in an isolated directory. Detection requires the installer marker, the requested version or a later version, and the runtime files.

Pass `-PublisherCertificateSha256` to `Detect` for a full signature and inventory check of the installed version, even when the requested minimum version is older. This reads every file. Without a pin, detection performs the faster structural checks described above.

Schedule upgrades and removal after users exit TypeOn. Uninstall first renames the installation directory. If a Windows file lock prevents that rename, the original installation remains in place. Installation verifies the staged copy before moving the previous installation. It rejects unsigned packages, unexpected publishers, invalid signatures, missing or changed files, version mismatches, and downgrades. The installer restores the previous directory if moving the verified copy into place fails. Uninstall removes the application tree and preserves user preferences and the centrally provisioned policy. To intentionally recover an older release, uninstall, then install the approved signed package for that version.

Run the isolated update test from this directory in PowerShell 7. It uses ephemeral certificates and exercises Windows PowerShell 5.1 and PowerShell 7 on disposable directories.

```powershell
.\Test-TypeOnDeployment.ps1 -OutputDirectory .\deployment-test-output
```

The Windows project links the MSVC runtime into the Rust checker. Use the desktop project to publish so the x64 compiler option applies. Before signing, run the PowerShell 7 payload probe. It reads PE headers without loading the binaries, checks native architecture and inspects direct and delayed imports in the top-level native executables and DLLs. It rejects external Visual C++ runtime imports and checks other dependencies against the package and the current Windows system directory. Windows API sets are resolved by the operating system. The Windows App SDK includes an ARM64 workloads companion alongside its x64 DLL.

Use the engine-only command for a quick checker build test. Neither command covers dynamic library loads or establishes compatibility with a clean Windows machine.

```powershell
./apps/windows/deployment/Test-TypeOnEngine.ps1 -Payload ./payload
./apps/windows/deployment/Test-TypeOnEngine.ps1 -Engine ./payload/writing_engine.dll
```

To check the probe itself, run the following against a current SDK publish. It copies the payload to a fresh directory, tests four substitutions and two missing dependencies, restores the copy and verifies it again.

```powershell
./apps/windows/deployment/Test-TypeOnNativeFailures.ps1 -PublishedPayload ./payload -OutputDirectory ./native-failure-test
```

### Portable desktop checks

Build a kit from a trusted x64 publish using PowerShell 7 on the build machine. Use a new output directory.

```powershell
./apps/windows/deployment/New-TypeOnSmokeKit.ps1 -PublishedPayload ./payload -OutputDirectory ./desktop-check
```

On a machine with Windows Sandbox, open `desktop-check/TypeOn.wsb` on the same host. The configuration uses an absolute path to the generated Kit folder. It maps only that folder read-only, disables networking and clipboard redirection and starts the checks in the guest. Record the console result before closing the guest. The guest has no writable host folder.

For a clean machine or VM, copy the complete Kit folder to a local disk. Use an interactive Windows desktop with no TypeOn instance running and a policy permitting these trusted scripts. From that folder run the following with 64-bit Windows PowerShell 5.1.

```powershell
powershell.exe -NoProfile -File .\Test-TypeOnSmokeKit.ps1
```

Each probe gets a disposable profile, a Windows-only search path and no inherited .NET runtime overrides. The checks cover tray registration and reopening, loaded .NET, WinUI and Rust module locations, offline correction and Undo in both themes, and draft recovery in the light theme. A local run still has access to installed system components. Record the machine and application hash with the result. Use the separate deployment test for signed upgrade and rollback.

The smoke test also checks that the main thread responds while exclusions are loading, a second launch reopens the desk and corrupt settings leave external checking disabled when app exclusions cannot be read.

### Optional screen reader, display and idle checks

For a standalone hardware test, publish the test editor from the same checkout and include it in a new kit. Keep it separate from the release payload. These examples use the cached .NET runtime packs and the local package source created above.

```powershell
$editor = './apps/windows/WritingAssistant.TestEditor/WritingAssistant.TestEditor.csproj'
dotnet restore $editor --artifacts-path ./evidence/build/editor-artifacts -r win-x64 -p:SelfContained=true -p:NuGetAudit=false --source ./evidence/build/offline-source
dotnet publish $editor --no-restore --artifacts-path ./evidence/build/editor-artifacts -c Release -r win-x64 --self-contained true -o ./evidence/build/editor-publish
./apps/windows/deployment/New-TypeOnSmokeKit.ps1 -PublishedPayload ./payload -PublishedTestEditor ./evidence/build/editor-publish -OutputDirectory ./hardware-check
```

Copy the generated Kit folder to the Windows test PC. Close TypeOn and leave the desktop unlocked. For a reader check, start only the intended reader. Run the corresponding command from Kit. The tests use a synthetic editor and may move the pointer or send keys to the test windows. Leave the keyboard and mouse idle during each run. Choose a fresh output directory outside the kit.

```powershell
powershell.exe -NoProfile -File .\Test-TypeOnHardware.ps1 -Check JAWS -OutputDirectory "$env:TEMP\TypeOn-JAWS"
powershell.exe -NoProfile -File .\Test-TypeOnHardware.ps1 -Check NVDA -OutputDirectory "$env:TEMP\TypeOn-NVDA"
powershell.exe -NoProfile -File .\Test-TypeOnHardware.ps1 -Check Displays -OutputDirectory "$env:TEMP\TypeOn-Displays"
powershell.exe -NoProfile -File .\Test-TypeOnHardware.ps1 -Check Idle -Seconds 300 -OutputDirectory "$env:TEMP\TypeOn-Idle"
```

The screen reader checks require one confirmation from the selected reader for both shortcut and launcher acceptance. Listen for the entire phrase “Suggestion applied” on each run. The script checks delivery and timing without recording audio. The display test reports a skip if Windows exposes only one scale. These tests run only when requested and are excluded from Sandbox startup.

The idle test runs three disposable sessions with checking enabled, paused and excluded for the test editor. The duration applies to each session. With checking enabled the test requires a painted underline before measurement and checks the final paint state. All three sessions must have zero editor reads during idle measurement. Paused and excluded sessions also require zero reads during startup. Each folder contains a summary with assembly hashes and a resource timeline. Input or a foreground change invalidates the run.

### Local upgrade and rollback

For an interactive local check of the published application, use a fresh, trusted, unsigned publish directory. The following command runs from the repository root in PowerShell 7. It inspects both the new payload and any previous payload supplied for recovery testing.

```powershell
./apps/windows/deployment/Test-TypeOnDeployment.ps1 -PublishedPayload ./payload -OutputDirectory ./evidence/build/deployment-smoke
```

The test signs manifests for two copies of the same build with a temporary certificate. A file present only in the first copy distinguishes the versions. It verifies install, upgrade, removal of stale files, deliberate recovery by reinstalling the earlier package and final uninstall. It launches the installed tray app after upgrade and recovery with a disposable profile. The source directory and certificate stores are unchanged. Test output contains diagnostic packages only. A successful run does not qualify a public signing identity, migration between different app builds, a clean PC or an administrator deployment.

To exercise two distinct builds, supply two trusted, unsigned, self-contained WinUI publish directories. Both builds must support the isolated draft QA switches and the review controls used by the probe. Run on an interactive desktop.

```powershell
./apps/windows/deployment/Test-TypeOnDeployment.ps1 -PreviousPublishedPayload ./previous -PublishedPayload ./payload -OutputDirectory ./evidence/build/deployment-continuity
```

The builds must differ in at least one of the seven product binaries. The driver compares the installed launcher, desktop assembly, focus integration, badge, managed engine, preferences library and Rust checker against the expected publish after each installation. Each draft session records these hashes in `ProductSHA256` and retains the original `SHA256` and `EngineSHA256` fields. The live test also checks that the running app loads its own checker. The older app switches to dark mode and saves a Unicode draft. The upgraded app reopens and revises it. Both sessions exercise grammar correction and Undo before saving. After uninstall and recovery the older app must read the revision. All sessions check the theme, draft identity and complete version text. Between sessions the installer must preserve the disposable profile byte for byte. Check `verification.json` for eight successful deployment steps and three draft sessions with build identities and hashes. Manifest versions 1.0.0 and 1.1.0 are test labels. Compatibility applies only to the builds and data formats exercised.

## Set a Windows policy

Use computer policy to deploy these string values in the 64-bit `HKLM\Software\Policies\TypeOn` key. Set `WorkOrigin` before setting `Deployment` to `Managed`. Keep the machine install in the standard Program Files path with its default administrative permissions. Windows Administrative Templates can provision the same registry values. [ADMX-backed policy](https://learn.microsoft.com/windows/client-management/understanding-admx-backed-policies)

| Value | Behavior |
| --- | --- |
| `Deployment` | `Available` permits a self-installed client. `Managed` requires the machine-installed application. `Blocked` disables checking. |
| `WorkOrigin` | HTTPS origin of the TypeOn work account service. When set, signed-out sessions and accounts from other origins cannot check. |
| `ExcludedApps` | Comma-separated executable names, including `.exe`. These exclusions apply alongside group and personal exclusions. |
| `ExcludedDomains` | Comma-separated DNS names for browser checking. `private.example` matches only that host. `*.private.example` matches its subdomains at any depth. Add both to cover both cases. |
| `Redact` | Comma-separated categories such as `Email,Phone,PaymentCard,UsSsn`. The desktop app masks selected values in both the passage and instruction before sending an inference request. |

The desktop app checks its account service at sign-in and refreshes the policy every 15 seconds. The last successful policy remains valid during a connection outage until its original deadline. A managed client requires a fresh authenticated policy after restart or account switch. Use an administrator-managed installation and work origin for offline enforcement across process restarts.

## Assign groups and features

Configure `ManagedPolicy` on the preferences service. Entries in `Accounts` must have an existing access key configured in `AccountKeys`. The app uses those work credentials to obtain the policy. The service reads assignments at startup. Policy lifetime is 30–900 seconds and defaults to 300. When an account has several groups, the strictest installation state applies and the service combines their exclusions and disabled features.

```json
{
  "ManagedPolicy": {
    "LifetimeSeconds": 300,
    "Groups": {
      "operations": {
        "Deployment": "Managed",
        "ExcludedApps": "notepad.exe",
        "ExcludedDomains": "private.example,*.private.example",
        "Redact": "Email,Phone,PaymentCard,UsSsn",
        "Disabled": "Rewrite,Authorship"
      },
      "support": {
        "Deployment": "Available",
        "Disabled": "Ai,WorkspaceAgents"
      }
    },
    "Accounts": {
      "operations-test": "operations",
      "support-test": "support"
    }
  }
}
```

`Ai` disables chat and generation. `Rewrite` disables desktop paragraph and sample generation independently of chat. `WorkspaceAgents` disables the local Writing Brief and Document Outline tasks. For managed Word Authorship, set `TYPEON_WORD_MANAGED_ORIGIN` on the managed add-in host to the same service origin before launching the host. This enables the work-policy check for tracking and report publishing. Distribute that add-in URL through the organization’s Office deployment. The management console and organization SSO integration still require an enrolled test environment.

### Browser domains and sensitive text

The desktop combines enrolled-device and account-group domain exclusions and redaction categories. With domain rules active, Chrome and Edge checking requires a verified document host from the accessibility provider. Browser chrome, unsupported document trees, and native Firefox fail closed when the origin is unavailable. The address bar and page title do not supply authority for the focused draft. Deploy equivalent rules to the companion’s [managed storage](../../browser/README.md) when it owns checking for the browser.

Masking uses one block character per UTF-16 unit and treats the original ranges as protected. A paragraph rewrite cannot replace a selection that intersects a protected range. Editing a verified neighboring suggestion preserves the sensitive value. The payment rule masks 13–19 digit sequences with optional spaces or hyphens, the national ID rule covers formatted US SSNs, and the phone rule covers US and international forms with explicit prefixes. These shape-based rules cover the documented categories and formats.

For a disposable local launch, `--exclude-domain=private.example,*.private.example` and `--redact=Email,Phone,PaymentCard,UsSsn` add restrictions to the desktop session.
