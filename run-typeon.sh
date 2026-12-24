#!/usr/bin/env bash
set -euo pipefail

mode=
build_args=()
usage() {
    printf 'Usage: bash run-typeon.sh [--build | --check] [--offline] [-- app options]\n' >&2
    exit 2
}
while (( $# )); do
    case "$1" in
        --build|--check) [[ -z "$mode" ]] || usage; mode=$1 ;;
        --offline) build_args=(--offline) ;;
        --) [[ "$mode" != --check ]] || usage; shift; break ;;
        *) usage ;;
    esac
    shift
done

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
output='apps/windows/WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64'
app="$output/WritingAssistant.exe"

# This is the developer build. Unlike a published installer it uses the installed .NET runtime.
check_outputs() {
    local file
    for file in WritingAssistant.{exe,dll,pri,deps.json,runtimeconfig.json} App.xbf MainWindow.xbf \
        WritingAssistant.{Badge,Engine,Focus}.dll TypeOn.Preferences.dll writing_engine.dll \
        Microsoft.UI.Xaml.dll WinRT.Runtime.dll nvdaControllerClient.dll \
        Microsoft.UI.Xaml/Themes/{generic,themeresources}.xbf; do
        if [[ ! -f "$output/$file" || ! -s "$output/$file" ]]; then
            printf 'Missing or empty build output: %s\n' "$file" >&2
            return 1
        fi
    done
}

check_inputs() {
    local reference=$1 changed
    shift
    changed=$(find "$@" \( -name bin -o -name obj -o -name target \) -type d -prune -o \
        -type f \( -name '*.cs' -o -name '*.xaml' -o -name '*.csproj' -o -name '*.props' \
        -o -name '*.targets' -o -name '*.manifest' -o -name '*.png' -o -name '*.ico' -o -name 'Export-ThemeResources.ps1' \
        -o -name '*.rs' -o -name 'Cargo.*' -o -name '*.tsv' -o -name '*.bin' \) \
        -newer "$output/$reference" -print -quit) || return 1
    if [[ -n "$changed" ]]; then
        printf 'Rebuild required: %s is newer than %s.\n' "$changed" "$reference" >&2
        return 1
    fi
}

check_current() {
    check_outputs || return 1
    # Cargo can update the native checker without changing the WinUI assembly.
    check_inputs writing_engine.dll engine || return 1
    check_inputs WritingAssistant.dll apps/windows/WritingAssistant apps/windows/Directory.Build.props || return 1
    check_inputs WritingAssistant.Engine.dll apps/windows/WritingAssistant.Engine || return 1
    check_inputs WritingAssistant.Badge.dll apps/windows/WritingAssistant.Badge || return 1
    check_inputs WritingAssistant.Focus.dll apps/windows/WritingAssistant.Focus || return 1
    check_inputs TypeOn.Preferences.dll shared/preferences || return 1
}

if [[ "$mode" == --check ]]; then
    source ./apps/windows/typeon-env.sh
    if ! check_current; then
        typeon_build_tools || exit 1
        printf 'Run Build-TypeOn.cmd to rebuild the desktop app.\n' >&2
        exit 1
    fi
    typeon_desktop_runtime
    printf 'TypeOn developer build is current.\n'
    exit 0
fi
if [[ "$mode" == --build ]] || ! check_current; then
    "$BASH" ./build-typeon.sh "${build_args[@]}"
    check_outputs || exit 1
fi

source ./apps/windows/typeon-env.sh
typeon_desktop_runtime
nohup "$app" "$@" </dev/null >/dev/null 2>&1 &
pid=$!
# Catch immediate loader failures without blocking the shell for the entire session.
sleep 2
if ! kill -0 "$pid" 2>/dev/null; then
    wait "$pid" || { printf 'TypeOn exited during startup (code %s). Check the .NET 10 Desktop Runtime and build output.\n' "$?" >&2; exit 1; }
fi
