# Sourced by both root scripts. Keep SDK and linker settings local to TypeOn.
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export VSCMD_SKIP_SENDTELEMETRY=1 VSCMD_SKIP_TLM=1
export POWERSHELL_TELEMETRY_OPTOUT=1 POWERSHELL_UPDATECHECK=Off

typeon_windows_env() {
    local profile sdk cargo tools native
    profile=$(cygpath -u "${USERPROFILE:-$HOME}")
    # Explorer can inherit a PATH from before the tools were installed.
    for sdk in "${DOTNET_ROOT_X64:-}" "${DOTNET_ROOT:-}" "$profile/.dotnet" "${PROGRAMFILES:-C:\Program Files}/dotnet"; do
        [[ -n "$sdk" ]] || continue
        sdk=$(cygpath -u "$sdk")
        [[ -f "$sdk/dotnet.exe" ]] || continue
        DOTNET_ROOT_X64=$(cygpath -aw "$sdk")
        export DOTNET_ROOT_X64
        export DOTNET_ROOT="$DOTNET_ROOT_X64"
        export PATH="$sdk:$PATH"
        break
    done
    cargo=$(cygpath -u "${CARGO_HOME:-$profile/.cargo}")
    if [[ -f "$cargo/bin/cargo.exe" ]]; then
        export PATH="$cargo/bin:$PATH"
    fi

    # Use a per-user Microsoft toolset when present. Otherwise rustc can
    # discover a normal Visual Studio installation or developer shell.
    tools=$(cygpath -u "${LOCALAPPDATA:-$profile/AppData/Local}")/TypeOn/BuildTools
    if [[ -f "$tools/vc/bin/Hostx64/x64/link.exe" && -f "$tools/vc/lib/x64/msvcrt.lib" &&
          -f "$tools/sdk/c/um/x64/kernel32.lib" && -f "$tools/sdk/c/ucrt/x64/ucrt.lib" ]]; then
        native=$(cygpath -aw "$tools")
        export PATH="$tools/vc/bin/Hostx64/x64:$PATH"
        export LIB="$native\vc\lib\x64;$native\sdk\c\um\x64;$native\sdk\c\ucrt\x64${LIB:+;$LIB}"
    fi
}

typeon_build_tools() {
    local missing=0
    if ! command -v dotnet.exe >/dev/null || ! dotnet.exe --list-sdks | grep -E '^(1[0-9]|[2-9][0-9])\.' >/dev/null; then
        printf 'Missing .NET 10 SDK for Windows x64. A runtime alone cannot build TypeOn.\n' >&2
        missing=1
    fi
    if ! RUSTUP_AUTO_INSTALL=0 cargo.exe --version >/dev/null 2>&1 ||
       ! RUSTUP_AUTO_INSTALL=0 rustc.exe --version >/dev/null 2>&1; then
        printf 'Cargo or rustc is unavailable. Install Rust for x86_64-pc-windows-msvc, the MSVC x64 build tools and Windows SDK.\n' >&2
        missing=1
    fi
    if (( missing )); then
        printf 'See START-HERE.md for the Windows build requirements.\n' >&2
        return 1
    fi
}

typeon_desktop_runtime() {
    if ! command -v dotnet.exe >/dev/null ||
       ! dotnet.exe --list-runtimes | grep -E '^Microsoft\.WindowsDesktop\.App 10\.' >/dev/null; then
        printf 'TypeOn needs the .NET 10 Desktop Runtime for Windows x64. The .NET 10 SDK includes it.\n' >&2
        return 1
    fi
}

if command -v cygpath >/dev/null; then
    typeon_windows_env
fi
