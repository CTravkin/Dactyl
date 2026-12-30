# Build both distributions from a clean, framework-dependent publish directory.
[CmdletBinding()]
param(
    [string]$Compiler,
    [string]$Output = (Join-Path $PSScriptRoot "../release/$(Get-Date -Format yyyyMMdd-HHmmss)")
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'Source/Dactyl.csproj'
$props = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup
$version = $props.Version
$build = $props.BuildNumber
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $build -notmatch '^\d+$') { throw 'Invalid project version' }
if (Test-Path -LiteralPath $Output) { throw "Choose a new output directory: $Output" }
$outDir = (New-Item -Path $Output -ItemType Directory).FullName
$work = Join-Path $outDir 'work'
$publish = Join-Path $work 'publish'
$artifacts = (New-Item -Path (Join-Path $outDir 'artifacts') -ItemType Directory).FullName
dotnet publish $project -c Release -p:Platform=x64 -r win-x64 --self-contained false -p:PublishSingleFile=true -p:AppHostDotNetSearch=Global -p:DebugType=None --nologo -o $publish
if ($LASTEXITCODE) { throw 'Publish failed' }
$files = Get-ChildItem -LiteralPath $publish -File
if (Compare-Object @('Dactyl.exe','LICENSE','NOTICE') $files.Name) { throw 'Unexpected publish layout' }
$exe = Get-Item -LiteralPath (Join-Path $publish 'Dactyl.exe')
if ($exe.VersionInfo.FileVersion -ne "$version.$build") { throw 'Version mismatch' }
$test = Start-Process -FilePath $exe.FullName -ArgumentList '--self-test' -WindowStyle Hidden -Wait -PassThru
if ($test.ExitCode) { throw "Published self-tests failed ($($test.ExitCode))" }

if (!$Compiler) {
    $installer = Join-Path $work 'inno.exe'
    $tools = Join-Path $work 'inno'
    Invoke-WebRequest -UseBasicParsing 'https://github.com/jrsoftware/issrc/releases/download/is-7_2_0_0/innosetup-7.2.0-preview-1-x64.exe' -OutFile $installer
    if ((Get-FileHash -LiteralPath $installer).Hash -ne '41b5b3d89c5e03a35edcf5a576e5e7813ac63a584bf6ce4c34b0263972b6bdaa') {
        throw 'Inno Setup 7.2.0 Preview 1 checksum mismatch'
    }
    $argsInno = '/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /PORTABLE=1 /NOICONS /DIR="' + $tools + '"'
    $install = Start-Process -FilePath $installer -ArgumentList $argsInno -WindowStyle Hidden -Wait -PassThru
    if ($install.ExitCode) { throw 'Inno Setup extraction failed' }
    $Compiler = Join-Path $tools 'ISCC.exe'
}
$marker = Join-Path $work 'portable.ini'
[IO.File]::WriteAllText($marker, "[Dactyl]" + [Environment]::NewLine)
# Embed a fixed command, never execute a script from the user's download directory.
$fetch = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'DesktopRuntime.ps1') | Where-Object { $_ -and $_ -notmatch '^#' }) -join '; '
if ($fetch.Contains('"')) { throw 'Unexpected command quoting' }
$escaped = $fetch.Replace("'", "''")
"const FetchRuntime = '$escaped';" | Set-Content -LiteralPath (Join-Path $work 'FetchRuntime.iss') -Encoding ascii
& $Compiler /Q "/DVersion=$version" "/DBuild=$build" "/DPayload=$publish" "/O$artifacts" (Join-Path $PSScriptRoot 'Dactyl.iss')
if ($LASTEXITCODE) { throw 'Setup compilation failed' }
$setup = Get-Item -LiteralPath (Join-Path $artifacts "Dactyl-$version-Setup-win-x64.exe")
$zip = Join-Path $artifacts "Dactyl-$version-win-x64.zip"
Compress-Archive -LiteralPath ($files.FullName + @($marker)) -DestinationPath $zip
$setup.FullName, $zip | ForEach-Object {
    "$((Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $_ -Leaf)"
} | Set-Content -LiteralPath (Join-Path $artifacts 'SHA256SUMS.txt') -Encoding ascii
Write-Output "Dactyl $version ($build) | $artifacts"
