param([Parameter(Mandatory=$true)][ValidateSet("check", "publish", "e13", "e18")][string]$Command)

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $sdk = Join-Path $HOME '.dotnet'
    if ((Test-Path (Join-Path $sdk 'dotnet.exe')) -or (Test-Path (Join-Path $sdk 'dotnet'))) {
        $env:PATH = "$sdk$([IO.Path]::PathSeparator)$env:PATH"
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot 'local'
    $env:TMPDIR = New-Item -ItemType Directory -Force (Join-Path $PSScriptRoot "local/tmp")
    $env:XDG_CONFIG_HOME = Join-Path $PSScriptRoot "local/config"
    $env:XDG_DATA_HOME = Join-Path $PSScriptRoot "local/share"
    $env:XDG_CACHE_HOME = Join-Path $PSScriptRoot "local/cache"
    $env:NUGET_PACKAGES = Join-Path $HOME '.nuget/packages'
    & dotnet run --project tools/Z001Diag.Build -- $Command
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
