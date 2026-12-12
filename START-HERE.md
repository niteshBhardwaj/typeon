# TypeOn on Windows

For [isolated offline checks](apps/qa/README.md), use the local Node and PowerShell scripts. They exercise review behavior, checker responses and layout calculations without installing dependencies, launching the application or opening a server.

## Build and test the current checkout

Double-click [Run-TypeOn.cmd](Run-TypeOn.cmd) in File Explorer, or run `bash ./run-typeon.sh` in Git Bash. It checks the desktop components and Rust engine against their respective build outputs and rebuilds if files are stale or missing. TypeOn starts at the right edge of the screen. Click the floating icon to open it. Use `bash ./run-typeon.sh --build` to explicitly build before launch.

For a read-only check, run `bash ./run-typeon.sh --check`. It reports the first missing, empty or stale output and exits with status 1 when a build is needed. It never launches TypeOn or starts a build. Opening TypeOn a second time brings the existing profile's workspace forward.

To build without opening TypeOn, double-click [Build-TypeOn.cmd](Build-TypeOn.cmd) or run `bash ./build-typeon.sh` in Git Bash.

From the Git root, use PowerShell with the .NET 10 SDK, Rust MSVC toolchain, and Windows SDK installed.

```powershell
dotnet build .\apps\windows\TypeOn.slnx -c Release -p:Platform=x64
dotnet test .\apps\windows\TypeOn.slnx -c Release -p:Platform=x64 --no-build --no-restore
cargo test --workspace --locked --manifest-path .\engine\Cargo.toml
```

The add-in tests also require Node.js and the Rust `wasm32-unknown-unknown` target. Build the add-ins before running the JavaScript tests.

```powershell
npm ci --prefix .\services\source-matches
npm ci --prefix .\services\ai-text
.\apps\browser\build.ps1
.\apps\word\build.ps1
.\apps\google-docs\build.ps1
$nodeTests = @(git ls-files --cached --others --exclude-standard -- ':(glob)**/*.test.mjs')
node --test $nodeTests
```

Local test reports, recordings, and protected profiles go in the ignored `evidence/` directory.

## Review a draft

Open the floating icon and select **Proofread**, or launch the executable with `--write` to go straight to the writing desk on startup. A new profile opens the welcome sample first. Use **Expand workspace** in the title bar for side-by-side review on wide displays.

**Check as I type** runs on this device. For documents above 32,768 UTF-16 units use **Check now**. Check now can also refresh a connected organization's guide. Online proofreading is a separate action.

**Accept all shown** applies only the visible category and skips dismissed suggestions. Use Ctrl+Z and Ctrl+Y in the editor to undo and redo text edits.

Choose **Undo last dismissal** to return to the most recently dismissed suggestion. If you dismissed more than one, **Restore all** brings them all back, switches to **All** and selects the last suggestion you dismissed. After a correction, TypeOn keeps your choices when the same wording is still available. Typing or changing profiles clears temporary decisions. Add a spelling exception to the dictionary to keep it across checks.

After a solution build, run the desktop review test with a disposable profile. The test opens its own window and closes it on completion.

```powershell
.\apps\windows\qa\Test-DraftReview.ps1 -AppPath .\apps\windows\WritingAssistant\bin\Release\net10.0-windows10.0.19041.0\win-x64\WritingAssistant.exe
```

## Starter workflow for an empty checkout

Use PowerShell from the **local checkout** of your new repository. The first visible result will be a blank C# WinUI window. The first writing-assistant milestone, at TASK-09, is an inline correction that works in another Windows app and can be undone with Ctrl+Z.

## 1. Put the files in your repo

If you created the repo on GitHub and haven't cloned it, use its **Code → HTTPS** clone URL:

```powershell
git clone <YOUR-REPOSITORY-URL> writing-assistant
cd writing-assistant
```

If you already have the repo locally, open that folder in PowerShell. Run `git rev-parse --show-toplevel` to see its root. Extract the **contents** of `windows-repo-starter.zip` there. In File Explorer, copy the two top-level files and the `docs` folder into the checkout. Keep their relative paths.

```text
your-repo/
  START-HERE.md
  Start-WindowsProject.ps1
  docs/
    desktop-build-plan/
      .gitignore
      README.md
      01-widget-and-inline-corrections.md
      02-shared-rust-engine.md
      03-host-integrations.md
      04-writing-and-ai.md
      05-documents-teams-and-agents.md
      06-testing-and-release.md
      07-feature-inventory.md
      08-windows-test-matrix.md
      09-execution-workflow.md
      run-workflow.ps1
```

The original handoff files to copy are the plan’s **ten Markdown files and one PowerShell runner**. The ZIP adds this guide, the setup script, and an ignore rule for machine-local progress. The old research PDFs, screenshots, `work/`, and `.workflow/` from the research workspace can stay there. A fresh checkout generates progress using its own paths. You can keep an existing root README, license, or Git configuration.

## 2. Check this machine and start the workflow

From the repo root:

```powershell
.\Start-WindowsProject.ps1
```

The script validates the plan for TASK-01, checks development tools for TASK-02, and saves an environment report. If tools are missing, it prints their names. Install the missing tools, open a **new PowerShell window in the same checkout**, and run the same command again.

- **C# and WinUI.** For the terminal route below, Microsoft's quickstart uses .NET SDK 10 or newer and WinApp CLI 0.6 or newer. Enable Windows **Developer Mode** for local deployment. The CLI is currently in public preview. Visual Studio's alternative is the **WinUI application development** workload and the C# **WinUI Blank App (Packaged)** template. [Microsoft WinUI quickstart](https://learn.microsoft.com/en-us/windows/apps/get-started/start-here?pivots=winui3-packaged-csharp)
- **Rust.** Install Rust with rustup and select the stable Windows **MSVC** host toolchain. The default x64 setup uses Visual C++ x64/x86 build tools and the Windows SDK. The previous research machine had those two Microsoft components. The setup script checks your machine again. [Rust installer](https://rustup.rs/) · [Rust Windows MSVC requirements](https://doc.rust-lang.org/rustc/platform-support/windows-msvc.html)

If you choose Microsoft's terminal route, install its tools using:

```powershell
winget install --id Microsoft.DotNet.SDK.10 --exact --source winget
winget install --id Microsoft.WinAppCli --exact --source winget
```

After reopening PowerShell, verify `dotnet --list-sdks`, `cargo --version`, `rustc -vV`, and, for the CLI route, `winapp --version`. The setup script checks the .NET, Rust and Windows build prerequisites. It leaves the WinUI template choice to you. Once setup passes, you should see **TASK-02 [Done]** and **TASK-03 [Ready]**.

## 3. Create and launch the first app

The Markdown describes the work. The runner tracks dependencies and executes build/test checks. **TASK-03 is where application source starts.** Choose one of the following routes.

### Using Codex

Open the **new repository folder** in Codex. Once TASK-02 passes, use this prompt:

> Implement TASK-03 in this Windows repository. Read docs/desktop-build-plan/09-execution-workflow.md and the first two design files. Start TASK-03 with the runner. Create a C# WinUI 3 desktop app with a notification-area entry, a separate test editor process, the Rust workspace with checker and checker-ffi, and a real C# smoke test that loads writing_engine.dll and round-trips a text fixture. Keep exactly one .sln or .slnx directly under apps/windows. Build and launch the app, run the Rust and C# tests, and save the actual evidence before finishing TASK-03. If a dependency is missing, identify it and keep the task open.

If you've already generated the blank window using the next section, tell Codex to reuse that project.

### Using PowerShell to see the first window yourself

Run these **once** from the repo root after prerequisites are installed. Start the workflow task, create the app with Microsoft's WinUI template, and launch it.

```powershell
.\docs\desktop-build-plan\run-workflow.ps1 Run -Id TASK-03
New-Item -ItemType Directory -Force -Path .\apps\windows | Out-Null
Push-Location .\apps\windows
try {
    winapp new --name WritingAssistant --template winui --use-defaults
    if ($LASTEXITCODE -ne 0) { throw 'WinUI project creation failed.' }
    Set-Location .\WritingAssistant
    winapp run
    if ($LASTEXITCODE -ne 0) { throw 'WinUI app launch failed.' }
} finally { Pop-Location }
```

Expected result: a blank WinUI window. For subsequent launches, use `winapp run` from `apps/windows/WritingAssistant`. When using Visual Studio instead, create the packaged C# WinUI project under `apps/windows`, choose the x64 target for the first build, and press **F5**. [Microsoft project and launch commands](https://learn.microsoft.com/en-us/windows/apps/dev-tools/winapp-cli/guides/winui)

To finish TASK-03 after the first window:

1. Keep exactly one solution (`.sln` or `.slnx`) **directly under `apps/windows`**. Add the UI app, a separate test editor process, and a test project to that solution. A template-generated solution inside the app subfolder does not satisfy the runner’s top-level lookup.
2. Create `engine/Cargo.toml` as the workspace manifest with library crates `engine/crates/checker` and `engine/crates/checker-ffi`. Build `checker-ffi` as a Windows `cdylib` named `writing_engine`. Configure the C# build to copy the architecture-matched DLL beside the app and test binaries. The runner builds Cargo's default target in Release, normally producing `engine/target/release/writing_engine.dll` on a native x64 setup. An explicit Cargo target triple adds a directory level. [Rust interface and build instructions](docs/desktop-build-plan/02-shared-rust-engine.md)
3. Implement the notification-area entry, test fixture, versioned C interface and a real C# test that uses the DLL. Run the smoke test and capture the build, launch and fixture results.
4. Save that record at `evidence/TASK-03-smoke.txt` or another actual path you choose. Then, from the repo root:

```powershell
$workflow = '.\docs\desktop-build-plan\run-workflow.ps1'
& $workflow Finish -Id TASK-03 -ProjectRoot . -Evidence '.\evidence\TASK-03-smoke.txt'
& $workflow Next
```

**Next** shows the host-field task. Keep working toward the badge, underline, and native Undo demonstration in TASK-09. Check in the plan and app source as you go. Keep machine-specific progress in the ignored `.workflow` directory. Before committing build outputs, add the customary ignore rules for Rust `target/`, Visual Studio `.vs/`, C# `bin/` and `obj/` to your repo's existing ignore configuration.

## If you copy only the original planning files

With the ten Markdown files and runner together in `docs/desktop-build-plan`, you can start directly from the repo root:

```powershell
$workflow = '.\docs\desktop-build-plan\run-workflow.ps1'
& $workflow Run -Id TASK-01
& $workflow Run -Id TASK-02
```

Record your repository, Windows version/CPU, SDKs, C++ tools and demo editor in an environment report, then use `Finish -Id TASK-02 -Evidence <path-to-your-report>`. The ZIP’s setup script automates this initial sequence. The [50-task workflow](docs/desktop-build-plan/09-execution-workflow.md) documents the commands for the rest of development.
