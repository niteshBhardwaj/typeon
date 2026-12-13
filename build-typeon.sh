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
exec dotnet.exe build apps/windows/TypeOn.slnx -c Release -p:Platform=x64 "$@"
