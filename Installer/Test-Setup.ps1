# Use a disposable Windows runner. Leave a failed installation intact for diagnosis.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Artifacts, [switch]$CurrentUserOnly)

$ErrorActionPreference = 'Stop'
$dir = Get-Item -LiteralPath $Artifacts
$work = (New-Item -ItemType Directory -Path (Join-Path $dir.Parent.FullName "smoke-$([guid]::NewGuid().ToString('N'))")).FullName
$version = ([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Source/Dactyl.csproj') -Raw)).Project.PropertyGroup.Version
$setup = Join-Path $dir.FullName "Dactyl_$version.exe"
$zip = Join-Path $dir.FullName "Dactyl_$version.zip"
$checksums = Get-Content -LiteralPath (Join-Path $dir.FullName "Dactyl_$version.sha256")
$key = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\CTravkin.Dactyl_is1'
$scopes = @('CURRENTUSER')
if (!$CurrentUserOnly) {
    if (!([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Testing the machine scope requires an elevated disposable runner'
    }
    $scopes += 'ALLUSERS'
}
function Assert-NoRegistration {
    if ((Test-Path "HKCU:\$key") -or (Test-Path "HKLM:\$key")) { throw 'Unexpected Dactyl registration' }
}
function Invoke-SetupCheck($file, $options, $success = $true) {
    $process = Start-Process -FilePath $file -ArgumentList "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART $options" -WindowStyle Hidden -Wait -PassThru
    if (($process.ExitCode -eq 0) -ne $success) { throw "Unexpected exit $($process.ExitCode) for $options" }
}
Assert-NoRegistration
foreach ($path in $setup, $zip) {
    $line = "$((Get-FileHash -LiteralPath $path).Hash)  $(Split-Path $path -Leaf)"
    if ($line -notin $checksums) { throw 'Checksum mismatch' }
}
Expand-Archive -LiteralPath $zip -DestinationPath "$work\archive"
Invoke-SetupCheck $setup "/PORTABLE /DIR=""$work\portable"""
Assert-NoRegistration
foreach ($file in 'Dactyl.exe', 'LICENSE', 'NOTICE', 'portable.ini') {
    if ((Get-FileHash "$work\archive\$file").Hash -ne (Get-FileHash "$work\portable\$file").Hash) { throw $file }
}
if (@(Get-ChildItem "$work\portable" -Force).Count -ne 4) { throw 'Unexpected portable files' }
Invoke-SetupCheck $setup "/CURRENTUSER /DIR=""$work\portable""" $false
Assert-NoRegistration
$shell = New-Object -ComObject WScript.Shell
foreach ($scope in $scopes) {
    $machine = $scope -eq 'ALLUSERS'
    $programs = if ($machine) { 'CommonPrograms' } else { 'Programs' }
    $desktop = if ($machine) { 'CommonDesktopDirectory' } else { 'DesktopDirectory' }
    $start = Join-Path ([Environment]::GetFolderPath($programs)) 'Dactyl.lnk'
    $link = Join-Path ([Environment]::GetFolderPath($desktop)) 'Dactyl.lnk'
    $path = if ($machine) { Join-Path $env:ProgramFiles "Dactyl-Test-$([guid]::NewGuid())" } else { "$work\user" }
    $hive = if ($machine) { "HKLM:\$key" } else { "HKCU:\$key" }
    if ((Test-Path $start) -or (Test-Path $link) -or (Test-Path $path)) { throw 'Existing Dactyl files' }
    $options = "/$scope /DIR=""$path"""
    Invoke-SetupCheck $setup $options
    if (!(Test-Path $hive) -or !(Test-Path $start) -or (Test-Path $link) -or
        $shell.CreateShortcut($start).TargetPath -ne "$path\Dactyl.exe" -or
        (Get-FileHash "$path\Dactyl.exe").Hash -ne (Get-FileHash "$work\archive\Dactyl.exe").Hash) {
        throw "Default $scope installation failed"
    }
    Invoke-SetupCheck $setup "$options /TASKS=""!startmenu,!desktopicon"""
    if ((Test-Path $start) -or (Test-Path $link)) { throw 'Shortcut deselection failed' }
    Invoke-SetupCheck $setup $options
    if ((Test-Path $start) -or (Test-Path $link)) { throw 'Upgrade lost task selection' }
    Invoke-SetupCheck "$path\unins000.exe" ''
    Assert-NoRegistration
    if (Test-Path "$path\Dactyl.exe") { throw 'Uninstallation failed' }
    Write-Output "$scope install, upgrade and uninstall passed"
}
