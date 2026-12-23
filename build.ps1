param([Parameter(Mandatory=$true)][ValidateSet("check", "publish", "e13", "e18", "installer")][string]$Command)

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
    if ($Command -eq 'installer') {
        if ($env:OS -ne 'Windows_NT') { throw 'Installer requires Windows and Inno Setup 6.' }
        $iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
        if (-not $iscc) {
            $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
                "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
                "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
                Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        }
        if (-not $iscc) { throw 'Install Inno Setup 6 or add ISCC.exe to PATH.' }
        & dotnet run --project tools/Z001Diag.Build -- publish
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        $version = ([xml](Get-Content -Raw Directory.Build.props)).Project.PropertyGroup.Version
        $folder = Join-Path $PSScriptRoot 'artifacts/stage-7-rc10'
        foreach ($rid in 'win-x64','win-arm64') {
            & $iscc "/DRid=$rid" "/DReleaseVersion=$version" 'installer/setup.iss'
            if ($LASTEXITCODE) { exit $LASTEXITCODE }
            $name = "z001-diag-$rid-setup.exe"
            $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $folder $name)).Hash.ToLowerInvariant()
            Add-Content -Encoding ASCII -LiteralPath (Join-Path $folder 'SHA256SUMS') -Value "$hash  $name"
        }
        exit 0
    }
    & dotnet run --project tools/Z001Diag.Build -- $Command
    exit $LASTEXITCODE
} finally {
    Pop-Location
}
