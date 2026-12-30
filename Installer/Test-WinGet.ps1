#Requires -Version 7.4
# Only run on an isolated GitHub-hosted Windows runner.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Artifacts,
    [Parameter(Mandatory)][ValidateSet('user','machine')][string]$TestScope
)
$ErrorActionPreference = 'Stop'
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows' -or
    $env:GITHUB_REPOSITORY -cne 'CTravkin/Dactyl' -or $env:GITHUB_EVENT_NAME -ne 'workflow_dispatch') {
    throw 'Use the manual WinGet workflow on a disposable Windows runner'
}
$version = ([xml](Get-Content "$PSScriptRoot/../Source/Dactyl.csproj" -Raw)).Project.PropertyGroup.Version
$manifest = & "$PSScriptRoot/New-WinGetManifest.ps1" -Artifacts $Artifacts
$scope = 'prerequisites'
function Show-WinGetDialog {
    # Read only the WinGet window on the disposable runner. Never accept a prompt.
    try {
        Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
        $root = [Windows.Automation.AutomationElement]::RootElement
        $condition = [Windows.Automation.Condition]::TrueCondition
        foreach ($window in $root.FindAll([Windows.Automation.TreeScope]::Children,$condition)) {
            $owner = Get-Process -Id $window.Current.ProcessId -ErrorAction Ignore
            if ($owner.ProcessName -notin 'winget','smartscreen','AppInstaller','AppInstallerCLI' -and
                $window.Current.Name -notmatch 'Dactyl|Security Warning|SmartScreen') { continue }
            Write-Output "Window: $($owner.ProcessName) $($window.Current.ClassName) $($window.Current.Name)"
            foreach ($item in $window.FindAll([Windows.Automation.TreeScope]::Descendants,$condition)) {
                $control = $item.Current
                if (!$control.IsPassword -and $control.ControlType.ProgrammaticName -in 'ControlType.Text','ControlType.Button') {
                    $text = $control.Name -replace 'https?://\S+', '[URL]' -replace '[\r\n]', ' '
                    if ($text) { Write-Output "WinGet dialog: $($text.Substring(0,[Math]::Min(200,$text.Length)))" }
                }
            }
        }
    } catch {
        Write-Warning 'The WinGet dialog could not be inspected'
    }
}
function Invoke-DactylWinGet {
    $log = Join-Path $env:RUNNER_TEMP "dactyl-$scope-$($args[0]).log"
    $info = [Diagnostics.ProcessStartInfo]::new((Get-Command winget.exe).Source)
    $info.UseShellExecute = $false
    foreach ($arg in $args) { $info.ArgumentList.Add($arg) }
    if ($args[0] -eq 'install') {
        $info.ArgumentList.Add('--log')
        $info.ArgumentList.Add($log)
    }
    Write-Output "WinGet $($args[0]) $scope"
    $process = [Diagnostics.Process]::Start($info)
    try {
        if (!$process.WaitForExit(120000)) {
            Show-WinGetDialog
            $logs = "$env:LOCALAPPDATA\Packages\Microsoft.DesktopAppInstaller_8wekyb3d8bbwe\LocalState\DiagOutputDir"
            Get-ChildItem -LiteralPath $logs -Filter 'WinGet-*.log' -ErrorAction Ignore |
                Sort-Object LastWriteTime -Descending | Select-Object -First 1 |
                Get-Content -Tail 40 | Where-Object { $_ -match 'ShellExecute|Installer args|Starting installer|MOTW|Starting package|[Ww]aiting for' } |
                ForEach-Object { $_ -replace 'https?://\S+', '[URL]' }
            Get-Process -Name 'winget','Dactyl*','is-*','windowsdesktop-runtime*','smartscreen','rundll32' -ErrorAction Ignore |
                Select-Object ProcessName, MainWindowTitle, Responding | Format-Table | Out-Host
            Get-CimInstance Win32_Process -Filter "Name LIKE 'Dactyl%' OR Name LIKE 'is-%.tmp'" |
                ForEach-Object { "$($_.Name) $([regex]::Matches($_.CommandLine,'(?i)/(?:verysilent|silent|sp-|suppressmsgboxes|norestart|allusers|currentuser|log)') -join ' ')" }
            throw "Timeout waiting for WinGet $($args[0]) $scope"
        }
        if ($process.ExitCode) { throw "WinGet $($args[0]) returned $($process.ExitCode)" }
    } catch {
        if (Test-Path -LiteralPath $log) {
            Get-Content -LiteralPath $log -Tail 30 | ForEach-Object { $_ -replace 'https?://\S+', '[URL]' }
        }
        throw
    } finally {
        $process.Dispose()
    }
}
Invoke-DactylWinGet validate --manifest $manifest
$agreements = @('--accept-source-agreements','--disable-interactivity')
$runtime = 'Microsoft.DotNet.DesktopRuntime.10'
Invoke-DactylWinGet show --exact --id $runtime --source winget --architecture x64 --scope machine @agreements
if (!(dotnet --list-runtimes | Select-String '^Microsoft\.WindowsDesktop\.App 10\.0\.\d+ ')) {
    Invoke-DactylWinGet install --id $runtime --exact --scope machine --architecture x64 --source winget --silent --accept-package-agreements @agreements
}
$key = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\CTravkin.Dactyl_is1'
$links = 'CommonPrograms','Programs','CommonDesktopDirectory','DesktopDirectory' | ForEach-Object {
    Join-Path ([Environment]::GetFolderPath($_)) 'Dactyl.lnk'
}
function Assert-DactylAbsent {
    foreach ($path in @("HKCU:\$key","HKLM:\$key") + $links) {
        if (Test-Path -LiteralPath $path) { throw "Unexpected Dactyl entry: $path" }
    }
}
$archive = Join-Path $env:RUNNER_TEMP 'Dactyl-reference'
Expand-Archive -LiteralPath "$Artifacts/Dactyl_$version.zip" -DestinationPath $archive
$expected = (Get-FileHash -LiteralPath "$archive/Dactyl.exe").Hash
function Test-DactylScope($scope, [switch]$Direct) {
    Assert-DactylAbsent
    $machine = $scope -eq 'machine'
    $hive, $other = $machine ? ('HKLM','HKCU') : ('HKCU','HKLM')
    $dir = $machine ? "$env:ProgramFiles\Dactyl" : "$env:LOCALAPPDATA\Programs\Dactyl"
    $exe = Join-Path $dir 'Dactyl.exe'
    if (Test-Path -LiteralPath $dir) { throw 'Existing Dactyl directory' }
    if ($Direct) {
        # Exercise resolution and ARP removal independently of the shell launch from a local manifest.
        $download = Join-Path $env:RUNNER_TEMP 'winget-download'
        Invoke-DactylWinGet download --manifest $manifest --scope $scope --architecture x64 --skip-dependencies --download-directory $download @agreements
        $setup = Join-Path $Artifacts "Dactyl_$version.exe"
        $files = @(Get-ChildItem -LiteralPath $download -File -Recurse -Filter '*.exe')
        if ($files.Count -ne 1 -or (Get-FileHash -LiteralPath $files[0].FullName).Hash -ne (Get-FileHash -LiteralPath $setup).Hash) {
            throw 'WinGet download does not match the verified release'
        }
        Write-Output "WinGet $scope download matches the verified release"
        $mode = $machine ? '/ALLUSERS' : '/CURRENTUSER'
        $p = Start-Process -FilePath $setup -ArgumentList "/SP- /VERYSILENT /SUPPRESSMSGBOXES /NORESTART $mode" -WindowStyle Hidden -PassThru
        if (!$p.WaitForExit(120000) -or $p.ExitCode) { throw "Direct setup failed for $scope" }
    } else {
        Invoke-DactylWinGet install --manifest $manifest --scope $scope --dependency-source winget --silent --accept-package-agreements @agreements
    }
    $entry = Get-ItemProperty -LiteralPath "$($hive):\$key"
    if ((Test-Path -LiteralPath "$($other):\$key") -or $entry.DisplayVersion -cne $version -or
        $entry.DisplayName -cne 'Dactyl' -or $entry.Publisher -cne 'Constantine Travkin' -or
        (Get-FileHash -LiteralPath $exe).Hash -ne $expected) { throw "Wrong $scope registration or binary" }
    $start = $machine ? $links[0] : $links[1]
    $existing = @($links | Where-Object { Test-Path -LiteralPath $_ })
    if ($existing.Count -ne 1 -or $existing[0] -ne $start -or
        (New-Object -ComObject WScript.Shell).CreateShortcut($start).TargetPath -ne $exe) {
        throw "Wrong $scope shortcuts"
    }
    Invoke-DactylWinGet uninstall --product-code CTravkin.Dactyl_is1 --scope $scope --silent @agreements
    Assert-DactylAbsent
    if (Test-Path -LiteralPath $exe) { throw "WinGet left the $scope executable" }
    $source = $Direct ? 'Direct setup' : 'WinGet install'
    Write-Output "$source ($scope) verified: binary, registration, shortcut and WinGet removal"
}
Test-DactylScope $TestScope -Direct
Test-DactylScope $TestScope
