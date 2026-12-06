[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(Mandatory)]
    [Guid]$PreviewId,

    [Parameter(Mandatory, ParameterSetName = 'Install')]
    [string]$Archive,

    [Parameter(Mandatory, ParameterSetName = 'Install')]
    [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string]$Sha256,

    [Parameter(Mandatory, ParameterSetName = 'Uninstall')]
    [switch]$Uninstall
)

$ErrorActionPreference = 'Stop'
if ($PreviewId -eq [Guid]::Empty) { throw 'Specify a nonempty fixture ID.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Run this local fixture installer with a standard Windows token.'
    }
} finally {
    $identity.Dispose()
}

$id = $PreviewId.ToString('N')
$root = Join-Path ([IO.Path]::GetFullPath([IO.Path]::GetTempPath())) "sweeply-preview-install-$id"
$program = Join-Path $root 'LocalAppData\Programs\Sweeply'
$startMenu = Join-Path $root 'RoamingAppData\Microsoft\Windows\Start Menu\Programs'
$link = Join-Path $startMenu 'Sweeply.lnk'
$marker = Join-Path $root 'preview-id.txt'
$key = "HKCU:\Software\SweeplyTests\$id\Install"
$names = @('Sweeply.exe', 'sweeply-mcp.exe')

function Assert-PlainPath([string]$Path) {
    while ($Path) {
        if (Test-Path -LiteralPath $Path) {
            $item = Get-Item -LiteralPath $Path -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reparse point in preview path: $Path"
            }
        }
        $Path = Split-Path -Path $Path -Parent
    }
}

function Remove-PreviewFiles {
    foreach ($file in @($link) + @($names | ForEach-Object { Join-Path $program $_ })) {
        Assert-PlainPath $file
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
    }
}

if ($Uninstall) {
    Assert-PlainPath $marker
    if (!(Test-Path -LiteralPath $marker -PathType Leaf) -or [IO.File]::ReadAllText($marker) -cne $id) {
        throw 'This preview installation is not owned by the given fixture ID.'
    }
    $record = Get-ItemProperty -LiteralPath $key
    if ($record.InstallLocation -cne $program) { throw 'Fixture registry record does not match the installation path.' }
    Remove-PreviewFiles
    Remove-Item -LiteralPath $key
    # Remove the ID key only if it has no other test records.
    $idKey = Split-Path -Path $key -Parent
    $registryKey = Get-Item -LiteralPath $idKey
    try { $isEmpty = $registryKey.SubKeyCount -eq 0 -and $registryKey.ValueCount -eq 0 }
    finally { $registryKey.Dispose() }
    if ($isEmpty) { Remove-Item -LiteralPath $idKey }
    [pscustomobject]@{ PreviewRoot = $root; Removed = $true }
    return
}

Assert-PlainPath $root
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath (Split-Path -Path $key -Parent))) {
    throw 'Use a fresh fixture ID for installation.'
}
Add-Type -AssemblyName System.IO.Compression
$archivePath = (Get-Item -LiteralPath $Archive).FullName
$stream = [IO.File]::Open($archivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
$created = $false
$registered = $false
try {
    if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne $Sha256) { throw 'ZIP SHA-256 mismatch.' }
    $stream.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        if ($zip.Entries.Count -ne $names.Count) { throw 'Unexpected preview ZIP contents.' }
        foreach ($name in $names) {
            $entry = $zip.GetEntry($name)
            if ($null -eq $entry -or $entry.Length -le 0 -or $entry.Length -gt 256MB) {
                throw "Missing or invalid preview entry: $name"
            }
        }
        New-Item -ItemType Directory -Path $root | Out-Null
        $created = $true
        New-Item -ItemType Directory -Force -Path $program, $startMenu | Out-Null
        foreach ($name in $names) {
            $entryStream = $zip.GetEntry($name).Open()
            try {
                $output = [IO.File]::Open((Join-Path $program $name), [IO.FileMode]::CreateNew)
                try { $entryStream.CopyTo($output) } finally { $output.Dispose() }
            } finally { $entryStream.Dispose() }
        }
    } finally { $zip.Dispose() }

    $app = Join-Path $program 'Sweeply.exe'
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($link)
    $shortcut.TargetPath = $app
    $shortcut.Arguments = "--page apps --fixture-id $id"
    $shortcut.WorkingDirectory = $program
    $shortcut.Save()

    New-Item -Path $key -Force | Out-Null
    $registered = $true
    $uninstallCommand = '"{0}" -NoProfile -File "{1}" -PreviewId {2} -Uninstall' -f
        (Join-Path $PSHOME 'powershell.exe'), $PSCommandPath, $id
    New-ItemProperty -LiteralPath $key -Name 'DisplayName' -Value 'Sweeply (local test)' | Out-Null
    New-ItemProperty -LiteralPath $key -Name 'InstallLocation' -Value $program | Out-Null
    New-ItemProperty -LiteralPath $key -Name 'UninstallString' -Value $uninstallCommand | Out-Null
    [IO.File]::WriteAllText($marker, $id)
    [pscustomobject]@{ PreviewRoot = $root; Application = $app; Shortcut = $link; RegistryKey = $key }
} catch {
    if ($registered) { Remove-Item -LiteralPath $key }
    if ($created) { Remove-PreviewFiles }
    throw
} finally { $stream.Dispose() }
