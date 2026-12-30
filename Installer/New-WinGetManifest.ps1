# Generate a local manifest set. Submission requires a public, immutable release.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Artifacts)

$ErrorActionPreference = 'Stop'
$id = 'CTravkin.Dactyl'
$repo = 'https://github.com/CTravkin/Dactyl'
$version = ([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Source/Dactyl.csproj') -Raw)).Project.PropertyGroup.Version
$exe = Get-Item -LiteralPath (Join-Path $Artifacts "Dactyl_$version.exe")
$hash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
$outDir = Join-Path $exe.Directory.Parent.FullName "manifests/c/CTravkin/Dactyl/$version"
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
function Write-DactylManifest($name, $schema, $type, $body) {
    $lines = @(
        "# yaml-language-server: `$schema=https://aka.ms/winget-manifest.$schema.1.28.0.schema.json"
        "PackageIdentifier: $id"
        "PackageVersion: $version"
        $body
        "ManifestType: $type"
        'ManifestVersion: 1.28.0'
    )
    $lines | Set-Content -LiteralPath (Join-Path $outDir "$id$name.yaml") -Encoding utf8NoBOM
}
Write-DactylManifest '' version version 'DefaultLocale: en-US'
Write-DactylManifest '.locale.en-US' defaultLocale defaultLocale @"
PackageLocale: en-US
Publisher: Constantine Travkin
PublisherUrl: https://github.com/CTravkin
PackageName: Dactyl
PackageUrl: $repo
License: MIT
LicenseUrl: $repo/blob/$version/LICENSE
ShortDescription: Manage Windows Hello fingerprints and test fingerprint readers on Windows.
Tags:
- biometrics
- fingerprint
- windows-hello
ReleaseNotesUrl: $repo/releases/tag/$version
"@
Write-DactylManifest '.installer' installer installer @"
InstallerType: inno
UpgradeBehavior: install
AppsAndFeaturesEntries:
- DisplayName: Dactyl
  Publisher: Constantine Travkin
  ProductCode: CTravkin.Dactyl_is1
Installers:
- Architecture: x64
  Scope: machine
  Dependencies:
    PackageDependencies:
    - PackageIdentifier: Microsoft.DotNet.DesktopRuntime.10
  InstallerUrl: $repo/releases/download/$version/$($exe.Name)
  InstallerSha256: $hash
  InstallerSwitches:
    Custom: /ALLUSERS
- Architecture: x64
  Scope: user
  Dependencies:
    ExternalDependencies:
    - Microsoft .NET 10 Desktop Runtime (x64)
  InstallerUrl: $repo/releases/download/$version/$($exe.Name)
  InstallerSha256: $hash
  InstallerSwitches:
    Custom: /CURRENTUSER
"@
Write-Output $outDir
