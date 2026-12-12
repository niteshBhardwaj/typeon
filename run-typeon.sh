#!/usr/bin/env bash
set -euo pipefail

mode=${1:-}
if (( $# > 1 )) || [[ -n "$mode" && "$mode" != --build && "$mode" != --check ]]; then
    printf 'Usage: bash run-typeon.sh [--build | --check]\n' >&2
    exit 2
fi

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
        -o -name '*.targets' -o -name '*.manifest' -o -name '*.png' -o -name 'Export-ThemeResources.ps1' \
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
    check_current || exit 1
    printf 'TypeOn developer build is current.\n'
    exit 0
fi
if [[ "$mode" == --build ]] || ! check_current; then
    bash ./build-typeon.sh
    check_outputs || exit 1
fi

nohup "$app" </dev/null >/dev/null 2>&1 &
