[CmdletBinding(DefaultParameterSetName = 'Install')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Install')]
    [string]$Archive,

    [Parameter(Mandatory, ParameterSetName = 'Install')]
    [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string]$Sha256,

    [Parameter(Mandatory, ParameterSetName = 'Uninstall')]
    [switch]$Uninstall,

    [Guid]$PreviewId
)

$ErrorActionPreference = 'Stop'
$fixture = $PSBoundParameters.ContainsKey('PreviewId')
if ($fixture -and $PreviewId -eq [Guid]::Empty) { throw 'Specify a nonempty fixture ID.' }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -or $identity.IsSystem) {
        throw 'Run the Sweeply installer with a standard Windows token.'
    }
} finally { $identity.Dispose() }

if ($fixture) {
    $id = $PreviewId.ToString('N')
    $root = Join-Path ([IO.Path]::GetTempPath()) "sweeply-preview-install-$id"
    $program = Join-Path $root 'LocalAppData\Programs\Sweeply'
    $startMenu = Join-Path $root 'RoamingAppData\Microsoft\Windows\Start Menu\Programs'
    $key = "HKCU:\Software\SweeplyTests\$id\Install"
    $label = 'Sweeply (local test)'
    $marker = Join-Path $root 'preview-id.txt'
} else {
    $id = 'Sweeply.Windows.UserInstall'
    $local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    $startMenu = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
    if (!$local -or !$startMenu) { throw 'Windows did not provide the current user installation folders.' }
    $program = Join-Path $local 'Programs\Sweeply'
    $root = $program
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Sweeply'
    $label = 'Sweeply'
    $marker = Join-Path $program 'user-install.txt'
}

$link = Join-Path $startMenu 'Sweeply.lnk'
$installedScript = Join-Path $program 'install.ps1'
$names = @('Sweeply.exe', 'sweeply-mcp.exe')
$app = Join-Path $program $names[0]
$stagedLink = Join-Path $program 'Sweeply.lnk'

function Assert-PlainPath([string]$Path) {
    while ($Path) {
        if (Test-Path -LiteralPath $Path) {
            $item = Get-Item -LiteralPath $Path -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "Reparse point in installation path: $Path"
            }
        }
        $Path = Split-Path -Path $Path -Parent
    }
}

function Remove-OwnedFile([string]$Path) {
    Assert-PlainPath $Path
    if (Test-Path -LiteralPath $Path -PathType Leaf) { Remove-Item -LiteralPath $Path }
}

function Remove-EmptyDirectory([string]$Path) {
    Assert-PlainPath $Path
    if ((Test-Path -LiteralPath $Path -PathType Container) -and
        !(Get-ChildItem -LiteralPath $Path -Force | Select-Object -First 1)) {
        [IO.Directory]::Delete($Path)
    }
}

if ($Uninstall) {
    Assert-PlainPath $marker
    if (!(Test-Path -LiteralPath $marker -PathType Leaf) -or [IO.File]::ReadAllText($marker) -cne $id) {
        throw 'Could not verify this Sweeply installation.'
    }
    $record = Get-ItemProperty -LiteralPath $key
    if ($record.InstallLocation -cne $program) { throw 'The registry record does not match the installation path.' }
    foreach ($file in $names) { Remove-OwnedFile (Join-Path $program $file) }
    Remove-OwnedFile $link
    Remove-OwnedFile $installedScript
    Remove-Item -LiteralPath $key
    Remove-OwnedFile $marker
    Remove-EmptyDirectory $program
    if ($fixture) {
        $idKey = Split-Path -Path $key -Parent
        $registryKey = Get-Item -LiteralPath $idKey
        try { $isEmpty = $registryKey.SubKeyCount -eq 0 -and $registryKey.ValueCount -eq 0 }
        finally { $registryKey.Dispose() }
        if ($isEmpty) { Remove-Item -LiteralPath $idKey }
    }
    [pscustomobject]@{ InstallationRoot = $root; Removed = $true }
    return
}

Assert-PlainPath $program
Assert-PlainPath $link
$registration = if ($fixture) { Split-Path -Path $key -Parent } else { $key }
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $link) -or (Test-Path -LiteralPath $registration)) {
    throw 'Sweeply installation files or registration already exist. Remove the previous installation first.'
}

Add-Type -AssemblyName System.IO.Compression
$archivePath = (Get-Item -LiteralPath $Archive).FullName
$stream = [IO.File]::Open($archivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
$created = $false
$registered = $false
$marked = $false
$linked = $false
try {
    if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -ne $Sha256) { throw 'ZIP SHA-256 mismatch.' }
    $stream.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        if ($zip.Entries.Count -ne $names.Count) { throw 'Unexpected Sweeply ZIP contents.' }
        foreach ($name in $names) {
            $entry = $zip.GetEntry($name)
            if ($null -eq $entry -or $entry.Length -le 0 -or $entry.Length -gt 256MB) {
                throw "Missing or invalid Sweeply ZIP entry: $name"
            }
        }
        New-Item -ItemType Directory -Path $root | Out-Null
        $created = $true
        New-Item -ItemType Directory -Force -Path $program, $startMenu | Out-Null
        Assert-PlainPath $program
        Assert-PlainPath $startMenu
        foreach ($name in $names) {
            $entryStream = $zip.GetEntry($name).Open()
            try {
                $output = [IO.File]::Open((Join-Path $program $name), [IO.FileMode]::CreateNew)
                try { $entryStream.CopyTo($output) } finally { $output.Dispose() }
            } finally { $entryStream.Dispose() }
        }
    } finally { $zip.Dispose() }

    [IO.File]::Copy($PSCommandPath, $installedScript, $false)
    # A downloaded install.ps1 carries the Mark of the Web, and File.Copy keeps it.
    # Clear it only on the files this run just placed in the installation folder.
    foreach ($placed in @($installedScript) + @($names | ForEach-Object { Join-Path $program $_ })) {
        Assert-PlainPath $placed
        Unblock-File -LiteralPath $placed
    }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($stagedLink)
    $shortcut.TargetPath = $app
    if ($fixture) { $shortcut.Arguments = "--page apps --fixture-id $id" }
    $shortcut.WorkingDirectory = $program
    # The shortcut and the installed-apps entry both show the icon embedded in Sweeply.exe.
    $shortcut.IconLocation = "$app,0"
    $shortcut.Save()
    [IO.File]::Move($stagedLink, $link)
    $linked = $true

    $powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    $uninstallCommand = '"{0}" -NoProfile -ExecutionPolicy Bypass -File "{1}" -Uninstall' -f $powershell, $installedScript
    if ($fixture) { $uninstallCommand += " -PreviewId $id" }
    if ($fixture) {
        if (!(Test-Path -LiteralPath 'HKCU:\Software\SweeplyTests')) {
            New-Item -Path 'HKCU:\Software\SweeplyTests' -Force | Out-Null
        }
        New-Item -Path $registration | Out-Null
    }
    New-Item -Path $key | Out-Null
    $registered = $true
    New-ItemProperty -LiteralPath $key -Name 'DisplayName' -Value $label | Out-Null
    New-ItemProperty -LiteralPath $key -Name 'InstallLocation' -Value $program | Out-Null
    New-ItemProperty -LiteralPath $key -Name 'DisplayIcon' -Value "$app,0" | Out-Null
    New-ItemProperty -LiteralPath $key -Name 'UninstallString' -Value $uninstallCommand | Out-Null
    $owner = [IO.File]::Open($marker, [IO.FileMode]::CreateNew)
    $marked = $true
    try {
        $bytes = [Text.Encoding]::UTF8.GetBytes($id)
        $owner.Write($bytes, 0, $bytes.Length)
    } finally { $owner.Dispose() }
    [pscustomobject]@{
        InstallationRoot = $root
        Application = $app
        Shortcut = $link
        RegistryKey = $key
        UninstallScript = $installedScript
    }
} catch {
    if ($marked) { Remove-OwnedFile $marker }
    if ($registered) { Remove-Item -LiteralPath $key }
    if ($linked) { Remove-OwnedFile $link }
    if ($created) {
        foreach ($name in $names) { Remove-OwnedFile (Join-Path $program $name) }
        Remove-OwnedFile $installedScript
        Remove-OwnedFile $stagedLink
        Remove-EmptyDirectory $program
    }
    throw
} finally { $stream.Dispose() }
