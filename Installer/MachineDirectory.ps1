# Executed only for all-users Setup. Reject ambiguous ACLs without changing them.
$ErrorActionPreference = 'Stop'
$env:PSModulePath = Join-Path $PSHOME 'Modules'
$trusted = @('S-1-5-18','S-1-5-32-544','S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
$readers = @('S-1-5-32-545','S-1-5-11','S-1-1-0')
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
    $readable = $false
    $inherited = $false
    foreach ($ace in $rules) {
        $identity = $ace.IdentityReference.Value
        if ($identity -in $trusted) { continue }
        $onlyChildren = $ace.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly
        $rights = [int]$ace.FileSystemRights
        if ($ace.AccessControlType -eq 'Deny') {
            if (($rights -band 0xA00200A9) -and (!$onlyChildren -or $checkInheritance)) { exit 1 }
            continue
        }
        if ($identity -in $readers) {
            $rx = (($rights -band 0x200A9) -eq 0x200A9) -or (($rights -band 0xA0000000) -eq 0xA0000000)
            if ($rx -and !$onlyChildren) { $readable = $true }
            if ($rx -and [int]$ace.InheritanceFlags -eq 3 -and !($ace.PropagationFlags -band 1)) { $inherited = $true }
        }
        if ($onlyChildren -and (!$checkInheritance -or $identity -eq 'S-1-3-0')) { continue }
        if ($rights -band $mask) { exit 1 }
    }
    if (!$readable -or ($checkInheritance -and !$inherited)) { exit 1 }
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
