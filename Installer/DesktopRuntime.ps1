# Run in Setup's private temporary directory. No user-supplied parameters.
$ErrorActionPreference = 'Stop'
# Do not inherit module resolution from a PowerShell 7 deployment host.
$env:PSModulePath = Join-Path $PSHOME 'Modules'
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Utility\Microsoft.PowerShell.Utility.psd1')
Import-Module (Join-Path $PSHOME 'Modules\Microsoft.PowerShell.Security\Microsoft.PowerShell.Security.psd1')
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$catalog = Invoke-RestMethod -Uri 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json' -TimeoutSec 45
$version = $catalog.'latest-runtime'
if ($version -notmatch '^10\.0\.[0-9]+$') { throw 'Unexpected runtime channel' }
$release = $catalog.releases | Where-Object { $_.windowsdesktop.version -eq $version } | Select-Object -First 1
$asset = @($release.windowsdesktop.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -eq 'windowsdesktop-runtime-win-x64.exe' })
if ($asset.Count -ne 1 -or $asset[0].hash -notmatch '^[a-fA-F0-9]{128}$') { throw 'Missing .NET Desktop Runtime x64' }
$uri = [uri]$asset[0].url
if ($uri.Scheme -ne 'https' -or $uri.Host -notin 'builds.dotnet.microsoft.com','download.microsoft.com','download.visualstudio.microsoft.com') { throw 'Unexpected download host' }
$file = Join-Path $PWD.Path 'windowsdesktop-runtime-x64.exe'
Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $file -TimeoutSec 300
if ((Get-FileHash -LiteralPath $file -Algorithm SHA512).Hash -ne $asset[0].hash) { throw 'Bad runtime checksum' }
$signature = Get-AuthenticodeSignature -LiteralPath $file
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') { throw 'Invalid Microsoft signature' }
