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
# Inno's header and side panel need PNGs. Center the original icon on transparent
# canvases with the wizard's proportions so it stays square in both themes.
Add-Type -AssemblyName PresentationCore
$source = [uri](Join-Path $root 'Source/Dactyl.ico')
$decoder = [Windows.Media.Imaging.BitmapDecoder]::Create($source, 'PreservePixelFormat', 'OnLoad')
$icon = $decoder.Frames | Sort-Object PixelWidth -Descending | Select-Object -First 1
foreach ($panel in @{ 'Header.png' = 328; 'Sidebar.png' = 628 }.GetEnumerator()) {
    $visual = [Windows.Media.DrawingVisual]::new()
    $context = $visual.RenderOpen()
    $context.DrawImage($icon, [Windows.Rect]::new(36, ($panel.Value - 256) / 2, 256, 256))
    $context.Close()
    $canvas = [Windows.Media.Imaging.RenderTargetBitmap]::new(328, $panel.Value, 96, 96, [Windows.Media.PixelFormats]::Pbgra32)
    $canvas.Render($visual)
    $png = [Windows.Media.Imaging.PngBitmapEncoder]::new()
    $png.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($canvas))
    $stream = [IO.File]::Create((Join-Path $work $panel.Key))
    try { $png.Save($stream) } finally { $stream.Dispose() }
}

$marker = Join-Path $work 'portable.ini'
[IO.File]::WriteAllText($marker, "[Dactyl]" + [Environment]::NewLine)
# Embed a fixed command, never execute a script from the user's download directory.
function ConvertTo-SetupCommand([string]$file) {
    $script = (Get-Content -LiteralPath (Join-Path $PSScriptRoot $file) | Where-Object { $_ -and $_ -notmatch '^\s*#' }) -join '; '
    if ($script.Contains('"') -or $script -match '[^\x20-\x7E]') { throw "Unexpected command text in $file" }
    $null = [ScriptBlock]::Create($script)
    return $script.Replace("'", "''")
}
@(
    "const FetchRuntime = '$(ConvertTo-SetupCommand 'DesktopRuntime.ps1')';"
    "const CheckMachineDir = '$(ConvertTo-SetupCommand 'MachineDirectory.ps1')';"
) | Set-Content -LiteralPath (Join-Path $work 'SetupCommands.iss') -Encoding ascii
& $Compiler /Q "/DVersion=$version" "/DBuild=$build" "/DPayload=$publish" "/O$artifacts" (Join-Path $PSScriptRoot 'Dactyl.iss')
if ($LASTEXITCODE) { throw 'Setup compilation failed' }
$setup = Get-Item -LiteralPath (Join-Path $artifacts "Dactyl_$version.exe")
$zip = Join-Path $artifacts "Dactyl_$version.zip"
Compress-Archive -LiteralPath ($files.FullName + @($marker)) -DestinationPath $zip
$setup.FullName, $zip | ForEach-Object {
    "$((Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant())  $(Split-Path $_ -Leaf)"
} | Set-Content -LiteralPath (Join-Path $artifacts 'SHA256.txt') -Encoding ascii
Write-Output "Dactyl $version ($build) | $artifacts"
