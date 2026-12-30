# Run only on a disposable Windows runner with administrator rights.
#Requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$IsWindows) {
    throw 'Use a fresh GitHub-hosted Windows runner for installation tests.'
}
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    dotnet build Source/Dactyl.csproj -c Release -p:Platform=x64 --nologo
    if ($LASTEXITCODE) { throw 'Build failed' }
    dotnet Source/bin/x64/Release/net10.0-windows/Dactyl.dll --self-test
    if ($LASTEXITCODE) { throw 'Application tests failed' }
    ./Installer/Build.ps1 -Output release/candidate
    ./Installer/Test-Setup.ps1 -Artifacts release/candidate/artifacts
    ./Installer/New-WinGetManifest.ps1 -Artifacts release/candidate/artifacts
    git diff --exit-code HEAD -- .
    if ($LASTEXITCODE) { throw 'Build changed tracked files' }
} finally {
    Pop-Location
}
