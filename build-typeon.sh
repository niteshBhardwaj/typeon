#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")"
exec dotnet.exe build apps/windows/TypeOn.slnx -c Release -p:Platform=x64 "$@"
