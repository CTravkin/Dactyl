# Executed only for all-users Setup. Reject ambiguous ACLs without changing them.
$ErrorActionPreference = 'Stop'
$env:PSModulePath = Join-Path $PSHOME 'Modules'
$trusted = @('S-1-5-18','S-1-5-32-544','S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
$sid = [Security.Principal.SecurityIdentifier]
$target = [IO.Path]::GetFullPath($env:DACTYL_SETUP_TARGET)
if ($target -notmatch '^[A-Za-z]:\\[^:]+' -or $target.Substring(2).Contains(':')) { exit 1 }
# Delete, delete-child, write DAC/owner, generic all and write.
$replace = 0x500D0040
# Also disallow modifying entries, files and their attributes inside the installation.
$modify = $replace -bor 0x116
function Assert-ProtectedItem($item, $mask, $checkInheritance) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { exit 1 }
    $acl = Get-Acl -LiteralPath $item.FullName
    if ($acl.GetOwner($sid).Value -notin $trusted) { exit 1 }
    $rules = $acl.GetAccessRules($true,$true,$sid)
    if (!$rules.Count) { exit 1 }
    foreach ($ace in $rules) {
        if ($ace.AccessControlType -ne 'Allow' -or $ace.IdentityReference.Value -in $trusted) { continue }
        if ($ace.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) {
            if (!$checkInheritance -or $ace.IdentityReference.Value -eq 'S-1-3-0') { continue }
        }
        if ([int]$ace.FileSystemRights -band $mask) { exit 1 }
    }
}
$folder = [IO.DirectoryInfo]::new($target)
$nearest = $true
while ($null -ne $folder) {
    if (Test-Path -LiteralPath $folder.FullName) {
        $folder = Get-Item -LiteralPath $folder.FullName -Force
        if (!$folder.PSIsContainer) { exit 1 }
        $mask = if ($nearest) { $modify } else { $replace }
        Assert-ProtectedItem $folder $mask $nearest
        $nearest = $false
    }
    $folder = $folder.Parent
}
if ($nearest) { exit 1 }
if (Test-Path -LiteralPath $target) {
    foreach ($entry in (Get-ChildItem -LiteralPath $target -Force)) {
        if ($entry.Name -match '^(Dactyl\.exe|LICENSE|NOTICE|unins[0-9]+\..+|.+\.dll)$') { Assert-ProtectedItem $entry $modify $false }
    }
}
