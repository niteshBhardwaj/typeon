#!/usr/bin/env bash
set -euo pipefail

mode=${1:-}
if (( $# > 1 )) || [[ -n "$mode" && "$mode" != --build ]]; then
    printf 'Usage: bash run-typeon.sh [--build]\n' >&2
    exit 2
fi

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
output='apps/windows/WritingAssistant/bin/Release/net10.0-windows10.0.19041.0/win-x64'
app="$output/WritingAssistant.exe"
assembly="$output/WritingAssistant.dll"

if [[ "$mode" == --build || ! -f "$app" || ! -f "$assembly" || ! -f "$output/writing_engine.dll" ]] ||
    [[ -n "$(find apps/windows shared/preferences services/preferences-sync engine \
        \( -name bin -o -name obj -o -name target \) -type d -prune -o \
        -type f \( -name '*.cs' -o -name '*.xaml' -o -name '*.csproj' -o -name '*.props' -o -name '*.rs' -o -name 'Cargo.*' \) \
        -newer "$assembly" -print -quit)" ]]; then
    bash ./build-typeon.sh
fi

nohup "$app" </dev/null >/dev/null 2>&1 &
