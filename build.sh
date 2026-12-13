#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
if [[ -x "$HOME/.dotnet/dotnet" ]]; then
    export PATH="$HOME/.dotnet:$PATH"
fi
mkdir -p local/tmp local/cache
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export TESTINGPLATFORM_TELEMETRY_OPTOUT=1
export DOTNET_CLI_HOME="$PWD/local"
export XDG_CACHE_HOME="$PWD/local/cache"
export XDG_CONFIG_HOME="$PWD/local/config" XDG_DATA_HOME="$PWD/local/share"
export TMPDIR="$PWD/local/tmp"
export NUGET_PACKAGES="$HOME/.nuget/packages"
exec dotnet run --project tools/Z001Diag.Build -- "$@"
