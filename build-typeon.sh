#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
source ./apps/windows/typeon-env.sh
typeon_build_tools
if [[ ${1:-} == --check ]]; then
    printf 'Found the .NET SDK, Cargo and rustc. No build was started.\n'
    exit 0
fi
if [[ ${1:-} == --offline ]]; then
    shift
    export CARGO_NET_OFFLINE=true RUSTUP_AUTO_INSTALL=0
    set -- --no-restore "$@"
fi
# A hidden tray instance still has the assemblies mapped. Check the exact
# developer build before MSBuild can update only part of the output folder.
default_output=true
for option in "$@"; do
    case "${option,,}" in
        *baseoutputpath=*|*outputpath=*|*outdir=*|--output|--output=*|-o|--artifacts-path|--artifacts-path=*)
            default_output=false ;;
    esac
done
desktop='apps/windows/WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64/WritingAssistant.exe'
if [[ $default_output == true && -f $desktop ]] && command -v powershell.exe >/dev/null && command -v cygpath >/dev/null; then
    if TYPEON_BUILD_EXE="$(cygpath -aw "$desktop")" powershell.exe -NoLogo -NoProfile -NonInteractive -Command '
        foreach ($app in (Get-Process -Name WritingAssistant -ErrorAction SilentlyContinue)) {
            if ($app.Path -eq $env:TYPEON_BUILD_EXE) { exit 0 }
        }
        exit 1'; then
        printf '%s\n' 'TypeOn is still running from this build. Save your draft and choose Quit from the tray or Preferences > Appearance and launcher > Quit TypeOn. Then run the build again.' >&2
        exit 1
    fi
fi
exec dotnet.exe build apps/windows/TypeOn.slnx -c Release -p:Platform=x64 "$@"
