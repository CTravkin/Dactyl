# Use a disposable Windows runner. Leave a failed installation intact for diagnosis.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Artifacts, [switch]$CurrentUserOnly)

$ErrorActionPreference = 'Stop'
$dir = Get-Item -LiteralPath $Artifacts
$work = (New-Item -ItemType Directory -Path (Join-Path $dir.Parent.FullName "smoke-$([guid]::NewGuid().ToString('N'))")).FullName
$version = ([xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Source/Dactyl.csproj') -Raw)).Project.PropertyGroup.Version
$setup = Join-Path $dir.FullName "Dactyl_$version.exe"
$zip = Join-Path $dir.FullName "Dactyl_$version.zip"
$checksums = Get-Content -LiteralPath (Join-Path $dir.FullName 'SHA256.txt')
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
$preferences = New-Item -ItemType Directory -Path "$work\portable\Data"
$settings = Join-Path $preferences.FullName 'settings.json'
'{"Language":"de"}' | Set-Content -LiteralPath $settings
$before = (Get-FileHash -LiteralPath $settings).Hash
Invoke-SetupCheck $setup "/PORTABLE /DIR=""$work\portable"""
if ($before -ne (Get-FileHash -LiteralPath $settings).Hash) { throw 'Portable upgrade changed preferences' }
Invoke-SetupCheck $setup "/PORTABLE /CURRENTUSER /DIR=""$work\conflict""" $false
Assert-NoRegistration
if (Test-Path "$work\conflict\Dactyl.exe") { throw 'Conflicting setup modes were accepted' }
Write-Output 'Portable install, upgrade and mode checks passed'
foreach ($mode in 'PORTABLE','CURRENTUSER') {
    $foreign = (New-Item -ItemType Directory -Path "$work\foreign-$mode").FullName
    foreach ($file in 'LICENSE','NOTICE') { Set-Content -LiteralPath "$foreign\$file" -Value 'not Dactyl' }
    Invoke-SetupCheck $setup "/$mode /DIR=""$foreign""" $false
    Assert-NoRegistration
    foreach ($file in 'LICENSE','NOTICE') {
        if ((Get-Content -LiteralPath "$foreign\$file" -Raw).Trim() -cne 'not Dactyl') { throw 'Foreign file changed' }
    }
    if (Test-Path "$foreign\Dactyl.exe") { throw 'Foreign folder was used' }
}
Write-Output 'Existing files preserved'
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
    if ($machine) {
        # Use only this disposable runner's new test directory. Leave other ACLs intact.
        $unsafe = New-Item -ItemType Directory -Path "$work\unsafe folder"
        $acl = Get-Acl -LiteralPath $unsafe.FullName
        $users = [Security.Principal.SecurityIdentifier]::new('S-1-5-32-545')
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($users, 'Modify', 'Allow'))
        Set-Acl -LiteralPath $unsafe.FullName -AclObject $acl
        Invoke-SetupCheck $setup "/ALLUSERS /DIR=""$($unsafe.FullName)""" $false
        Assert-NoRegistration
        if ((Test-Path (Join-Path $unsafe.FullName 'Dactyl.exe')) -or (Test-Path $start) -or (Test-Path $link)) {
            throw 'Unsafe all-users folder was used'
        }
        Write-Output 'Unsafe all-users path check passed'
    }
    $uninstaller = 'unins000.exe'
    if (!$machine) {
        $null = New-Item -ItemType Directory -Path $path
        Set-Content -LiteralPath "$path\unins000.msg" -Value 'reserved'
        $uninstaller = 'unins001.exe'
    }
    $options = "/$scope /DIR=""$path"""
    Invoke-SetupCheck $setup $options
    if (!(Test-Path $hive) -or !(Test-Path $start) -or (Test-Path $link) -or
        $shell.CreateShortcut($start).TargetPath -ne "$path\Dactyl.exe" -or
        (Get-FileHash "$path\Dactyl.exe").Hash -ne (Get-FileHash "$work\archive\Dactyl.exe").Hash) {
        throw "Default $scope installation failed"
    }
    $entry = Get-ItemProperty -LiteralPath $hive
    if ($entry.PSChildName -cne 'CTravkin.Dactyl_is1' -or $entry.DisplayName -cne 'Dactyl' -or
        $entry.Publisher -cne 'Constantine Travkin' -or $entry.DisplayVersion -cne $version) {
        throw "Unexpected $scope registration for WinGet"
    }
    Write-Output "$scope WinGet registration verified"
    # Simulate a stale registration without touching any pre-existing files.
    if (!$machine) {
        $exePath = Join-Path $path 'Dactyl.exe'
        $heldPath = Join-Path $path 'Dactyl.held'
        if ((Resolve-Path -LiteralPath $exePath).Path -ne "$work\user\Dactyl.exe" -or (Test-Path $heldPath)) {
            throw 'Unexpected fixture path'
        }
        Rename-Item -LiteralPath $exePath -NewName 'Dactyl.held'
        try {
            Invoke-SetupCheck $setup $options $false
            if (Test-Path $exePath) { throw 'Stale registration accepted' }
        } finally {
            if (!(Test-Path $exePath)) { Rename-Item -LiteralPath $heldPath -NewName 'Dactyl.exe' }
        }
        Write-Output 'Stale registration rejected'
    }
    Invoke-SetupCheck $setup "$options /TASKS=""!startmenu,desktopicon"""
    if ((Test-Path $start) -or !(Test-Path $link) -or
        $shell.CreateShortcut($link).TargetPath -ne "$path\Dactyl.exe") { throw 'Desktop-only shortcut failed' }
    Invoke-SetupCheck $setup "$options /TASKS=""!startmenu,!desktopicon"""
    if ((Test-Path $start) -or (Test-Path $link)) { throw 'Shortcut deselection failed' }
    Invoke-SetupCheck $setup $options
    if ((Test-Path $start) -or (Test-Path $link)) { throw 'Upgrade lost task selection' }
    Invoke-SetupCheck "$path\$uninstaller" ''
    if (!$machine) {
        if ((Get-Content -LiteralPath "$path\unins000.msg" -Raw).Trim() -cne 'reserved') {
            throw 'Existing uninstaller file was modified'
        }
        Write-Output 'Numbered uninstaller upgrade passed'
    }
    Assert-NoRegistration
    if (Test-Path "$path\Dactyl.exe") { throw 'Uninstallation failed' }
    Write-Output "$scope install, upgrade and uninstall passed"
}
