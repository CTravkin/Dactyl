#Requires -Version 7.4
# The workflow can stage a draft. Publishing is a separate, explicit local operation.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Preflight','Draft','Verify','Publish','CheckPublic')][string]$Action,
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z')][string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$repo = 'CTravkin/Dactyl'
$api = "repos/$repo"
$project = ([xml](Get-Content -LiteralPath "$root/Source/Dactyl.csproj" -Raw)).Project.PropertyGroup
if ($Version -cne $project.Version) { throw 'Version must match Source/Dactyl.csproj' }
$files = @("Dactyl_$Version.exe","Dactyl_$Version.zip",'SHA256.txt')
$notes = "$PSScriptRoot/ReleaseNotes/$Version.md"
$workflow = "$repo/.github/workflows/release.yml"
$sha = git -C $root rev-parse HEAD
if ($LASTEXITCODE -or $sha -cnotmatch '^[a-f0-9]{40}$') { throw 'Cannot resolve HEAD' }
git -C $root diff --quiet HEAD --
if ($LASTEXITCODE) { throw 'Tracked files differ from HEAD' }

function Invoke-ReleaseGh {
    $value = & gh @args
    if ($LASTEXITCODE) { throw "gh $($args[0]) failed ($LASTEXITCODE)" }
    return $value
}
function Assert-ReleaseTip {
    $tip = Invoke-ReleaseGh api "$api/git/ref/heads/release" --jq '.object.sha'
    if ($tip -cne $sha) { throw 'HEAD must match the remote release branch' }
}
function Get-ReleaseRecord {
    $ids = @(Invoke-ReleaseGh api "$api/releases?per_page=100" --paginate --jq ('.[] | select(.tag_name == "' + $Version + '") | .id'))
    if ($ids.Count -ne 1) { throw "Expected exactly one GitHub release for $Version" }
    Invoke-ReleaseGh api "$api/releases/$($ids[0])" | ConvertFrom-Json
}
function Assert-TagAvailable {
    $tags = @(Invoke-ReleaseGh api "$api/git/matching-refs/tags/$Version" --jq '.[].ref')
    if ("refs/tags/$Version" -cin $tags) { throw "Tag $Version already exists" }
}
function Assert-ReleaseFiles($record, $folder, [bool]$isDraft) {
    if ($record.draft -ne $isDraft -or $record.prerelease -or $record.tag_name -cne $Version -or
        $record.target_commitish -cne $sha -or $record.assets.Count -ne 3 -or
        (Compare-Object $files @($record.assets.name) -CaseSensitive)) { throw 'Unexpected release target, state or asset list' }
    $checks = @(Get-Content -LiteralPath "$folder/SHA256.txt")
    if ($checks.Count -ne 2) { throw 'Expected exactly two checksums' }
    foreach ($asset in $record.assets) {
        $file = Get-Item -LiteralPath (Join-Path $folder $asset.name)
        $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($asset.state -ne 'uploaded' -or $asset.size -ne $file.Length -or $asset.digest -cne "sha256:$hash") {
            throw "GitHub digest or size mismatch for $($file.Name)"
        }
        if ($file.Name -ne 'SHA256.txt' -and "$hash  $($file.Name)" -cnotin $checks) { throw 'Checksum mismatch' }
        Write-Host "$hash  $($file.Name)"
    }
    if ((Get-Item -LiteralPath "$folder/$($files[0])").VersionInfo.FileVersion.Trim() -ne "$Version.$($project.BuildNumber)") {
        throw 'Setup version mismatch'
    }
}

Assert-ReleaseTip
if ($Action -in 'Preflight','Draft') {
    if ($env:GITHUB_WORKFLOW_REF -cne "$workflow@refs/heads/release" -or $env:GITHUB_EVENT_NAME -ne 'workflow_dispatch' -or
        $env:GITHUB_SHA -cne $sha -or $env:GITHUB_REF -ne 'refs/heads/release') { throw 'Use the release workflow on release' }
    if (!(Test-Path -LiteralPath $notes -PathType Leaf) -or !(Get-Content -LiteralPath $notes -Raw).Trim()) {
        throw "Missing release notes for $Version"
    }
    Assert-TagAvailable
    $used = @(Invoke-ReleaseGh api "$api/releases?per_page=100" --paginate --jq '.[].tag_name')
    if ($Version -cin $used) { throw 'Release already exists. Review it without replacing its files.' }
    if ($Action -eq 'Preflight') { return }
    $folder = "$root/release/candidate/artifacts"
    $paths = $files | ForEach-Object { (Get-Item -LiteralPath (Join-Path $folder $_)).FullName }
    Invoke-ReleaseGh release create $Version --repo $repo --target $sha --draft --title "Dactyl $Version" --notes-file $notes @paths
    Assert-ReleaseFiles (Get-ReleaseRecord) $folder $true
    return
}

if (!$IsWindows) { throw 'Use Windows with WinGet for release verification' }
if ($Action -eq 'Publish' -and ($env:GITHUB_ACTIONS -or (git -C $root branch --show-current) -cne 'release')) {
    throw 'Publish locally from the release branch'
}
$draft = $Action -ne 'CheckPublic'
$record = Get-ReleaseRecord
if ($record.draft -ne $draft) { throw 'Unexpected draft status' }
if ($draft) { Assert-TagAvailable }
$outputDir = New-Item -ItemType Directory -Path "$root/release/$Version-$(Get-Date -Format yyyyMMdd-HHmmss-fff)"
$folder = (New-Item -ItemType Directory -Path (Join-Path $outputDir.FullName 'artifacts')).FullName
if ($draft) {
    Invoke-ReleaseGh release download $Version --repo $repo --dir $folder --pattern 'Dactyl_*.exe' --pattern 'Dactyl_*.zip' --pattern 'SHA256.txt'
} else {
    $tagSha = Invoke-ReleaseGh api "$api/commits/$Version" --jq '.sha'
    if ($tagSha -cne $sha) { throw 'Public tag does not match the release commit' }
    foreach ($file in $files) {
        Invoke-WebRequest -Uri "https://github.com/$repo/releases/download/$Version/$file" -OutFile "$folder/$file"
    }
    if ($record.immutable) { Invoke-ReleaseGh release verify $Version --repo $repo }
}
Assert-ReleaseFiles $record $folder $draft
foreach ($file in $files) {
    Invoke-ReleaseGh attestation verify "$folder/$file" --repo $repo --source-ref 'refs/heads/release' --source-digest $sha --signer-workflow $workflow --deny-self-hosted-runners
}
$manifest = & "$PSScriptRoot/New-WinGetManifest.ps1" -Artifacts $folder
winget validate --manifest $manifest
if ($LASTEXITCODE) { throw 'WinGet validation failed' }
Write-Host "Verified $Version ($($project.BuildNumber)) at $sha"
Write-Host "Files: $folder"
Write-Host "WinGet: $manifest"
if ($Action -eq 'Publish') {
    Assert-ReleaseTip
    Assert-TagAvailable
    $latest = Get-ReleaseRecord
    if ($latest.id -ne $record.id -or $latest.updated_at -ne $record.updated_at) { throw 'Draft changed during verification' }
    Assert-ReleaseFiles $latest $folder $true
    Invoke-ReleaseGh api --method PATCH "$api/releases/$($record.id)" -F draft=false -f make_latest=true --jq '.html_url'
    Write-Host "Run CheckPublic for $Version before submitting the manifests."
}
