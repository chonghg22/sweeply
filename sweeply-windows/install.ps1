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
# sweeply-elevate.exe is the administrator helper. It runs elevated only when Sweeply starts it through UAC; installing needs no administrator.
$names = @('Sweeply.exe', 'sweeply-mcp.exe', 'sweeply-elevate.exe')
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


# Files this script places in the installation folder. An upgrade replaces only these.
$payload = @($names) + @('install.ps1')
$allowed = @($payload)
if (!$fixture) { $allowed += 'user-install.txt' }

# An existing installation is ours only when the ownership marker, the registry record and the
# folder contents all match what this script writes. Anything else is left untouched.
function Test-OwnedInstallation {
    Assert-PlainPath $marker
    if (!(Test-Path -LiteralPath $marker -PathType Leaf) -or [IO.File]::ReadAllText($marker) -cne $id) { return $false }
    if (!(Test-Path -LiteralPath $key)) { return $false }
    if ((Get-ItemProperty -LiteralPath $key).InstallLocation -cne $program) { return $false }
    if (!(Test-Path -LiteralPath $program -PathType Container)) { return $false }
    foreach ($item in Get-ChildItem -LiteralPath $program -Force) {
        if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $false }
        if ($allowed -notcontains $item.Name) { return $false }
    }
    if ((Test-Path -LiteralPath $link) -and !(Test-Path -LiteralPath $link -PathType Leaf)) { return $false }
    return $true
}

function Get-RunningSweeply {
    $paths = $names | ForEach-Object { Join-Path $program $_ }
    Get-Process -Name ($names | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) }) -ErrorAction SilentlyContinue |
        Where-Object {
            $path = $null
            try { $path = $_.Path } catch { }
            # A process whose image path cannot be read could be ours; treat it as running.
            !$path -or ($paths -contains $path)
        }
}

function Get-AppVersion([string]$Path) {
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path).ProductVersion
    if ($version) { $version = ($version -split '\+', 2)[0].Trim() }
    if ($version -match '^\d+(\.\d+){1,3}([-.][0-9A-Za-z.-]+)?$') { return $version }
    return $null
}

function Write-Payload($Zip, [string]$Directory) {
    foreach ($name in $names) {
        $entry = $Zip.GetEntry($name)
        $entryStream = $entry.Open()
        try {
            $path = Join-Path $Directory $name
            $output = [IO.File]::Open($path, [IO.FileMode]::CreateNew)
            try { $entryStream.CopyTo($output) } finally { $output.Dispose() }
        } finally { $entryStream.Dispose() }
        if ((Get-Item -LiteralPath $path).Length -ne $entry.Length) { throw "Extracted file size mismatch: $name" }
    }
    $script = Join-Path $Directory 'install.ps1'
    [IO.File]::Copy($PSCommandPath, $script, $false)
    if ((Get-FileHash -LiteralPath $script -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash) {
        throw 'Copied install.ps1 does not match the running installer.'
    }
    # A downloaded install.ps1 carries the Mark of the Web, and File.Copy keeps it.
    # Clear it only on the files this run just placed.
    foreach ($name in $payload) {
        $placed = Join-Path $Directory $name
        Assert-PlainPath $placed
        Unblock-File -LiteralPath $placed
    }
}

function New-SweeplyShortcut([string]$Path) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($Path)
    $shortcut.TargetPath = $app
    if ($fixture) { $shortcut.Arguments = "--page apps --fixture-id $id" }
    $shortcut.WorkingDirectory = $program
    # The shortcut and the installed-apps entry both show the icon embedded in Sweeply.exe.
    $shortcut.IconLocation = "$app,0"
    $shortcut.Save()
}

function Set-Registration([string]$Version) {
    $powershell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
    $uninstallCommand = '"{0}" -NoProfile -ExecutionPolicy Bypass -File "{1}" -Uninstall' -f $powershell, $installedScript
    if ($fixture) { $uninstallCommand += " -PreviewId $id" }
    Set-ItemProperty -LiteralPath $key -Name 'DisplayName' -Value $label
    Set-ItemProperty -LiteralPath $key -Name 'InstallLocation' -Value $program
    Set-ItemProperty -LiteralPath $key -Name 'DisplayIcon' -Value "$app,0"
    Set-ItemProperty -LiteralPath $key -Name 'UninstallString' -Value $uninstallCommand
    if ($Version) {
        Set-ItemProperty -LiteralPath $key -Name 'DisplayVersion' -Value $Version
    } elseif ($null -ne (Get-ItemProperty -LiteralPath $key).DisplayVersion) {
        Remove-ItemProperty -LiteralPath $key -Name 'DisplayVersion'
    }
}

Assert-PlainPath $program
Assert-PlainPath $link
Assert-PlainPath $marker
$registration = if ($fixture) { Split-Path -Path $key -Parent } else { $key }
$upgrade = $false
if ((Test-Path -LiteralPath $root) -or (Test-Path -LiteralPath $link) -or (Test-Path -LiteralPath $registration)) {
    if (!(Test-OwnedInstallation)) {
        throw 'Sweeply installation files or registration already exist. Remove the previous installation first.'
    }
    $upgrade = $true
}

Add-Type -AssemblyName System.IO.Compression
$archivePath = (Get-Item -LiteralPath $Archive).FullName
$stream = [IO.File]::Open($archivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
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
        if ($upgrade) {
            # Stage next to the installation folder so the swap is a same-volume rename.
            $parent = Split-Path -Path $program -Parent
            $token = [Guid]::NewGuid().ToString('N')
            $staging = Join-Path $parent ".Sweeply-upgrade-$token"
            $backup = Join-Path $parent ".Sweeply-previous-$token"
            Assert-PlainPath $parent
            if ([IO.Path]::GetPathRoot($staging) -ne [IO.Path]::GetPathRoot($program)) { throw 'Staging folder is on another volume.' }
            [IO.Directory]::CreateDirectory($staging) | Out-Null
            Assert-PlainPath $staging
        }
        try {
            if ($upgrade) { Write-Payload $zip $staging }
        } catch {
            foreach ($name in $payload) { Remove-OwnedFile (Join-Path $staging $name) }
            Remove-EmptyDirectory $staging
            throw
        }
        if (!$upgrade) {
            # Fresh installation: the folder does not exist yet, so files go straight into it.
            $created = $false; $registered = $false; $marked = $false; $linked = $false
            $stagedLink = Join-Path $program 'Sweeply.lnk'
            try {
                New-Item -ItemType Directory -Path $root | Out-Null
                $created = $true
                New-Item -ItemType Directory -Force -Path $program, $startMenu | Out-Null
                Assert-PlainPath $program
                Assert-PlainPath $startMenu
                Write-Payload $zip $program
                New-SweeplyShortcut $stagedLink
                [IO.File]::Move($stagedLink, $link)
                $linked = $true
                if ($fixture) {
                    if (!(Test-Path -LiteralPath 'HKCU:\Software\SweeplyTests')) {
                        New-Item -Path 'HKCU:\Software\SweeplyTests' -Force | Out-Null
                    }
                    New-Item -Path $registration | Out-Null
                }
                New-Item -Path $key | Out-Null
                $registered = $true
                Set-Registration (Get-AppVersion $app)
                $owner = [IO.File]::Open($marker, [IO.FileMode]::CreateNew)
                $marked = $true
                try {
                    $bytes = [Text.Encoding]::UTF8.GetBytes($id)
                    $owner.Write($bytes, 0, $bytes.Length)
                } finally { $owner.Dispose() }
            } catch {
                if ($marked) { Remove-OwnedFile $marker }
                if ($registered) { Remove-Item -LiteralPath $key }
                if ($linked) { Remove-OwnedFile $link }
                if ($created) {
                    foreach ($name in $payload) { Remove-OwnedFile (Join-Path $program $name) }
                    Remove-OwnedFile $stagedLink
                    Remove-EmptyDirectory $program
                }
                throw
            }
        }
    } finally { $zip.Dispose() }

    if ($upgrade) {
        $version = Get-AppVersion (Join-Path $staging $names[0])
        $moved = [Collections.Generic.List[string]]::new()
        $placed = [Collections.Generic.List[string]]::new()
        $linkBackup = Join-Path $backup 'Sweeply.lnk'
        $newLink = Join-Path $staging 'Sweeply.lnk'
        $linkMoved = $false; $linkPlaced = $false; $backupCreated = $false; $registryTouched = $false
        $previous = Get-ItemProperty -LiteralPath $key
        $properties = 'DisplayName', 'InstallLocation', 'DisplayIcon', 'UninstallString', 'DisplayVersion'
        $succeeded = $false
        try {
            # Never stop a running Sweeply. Ask the user to close it instead.
            if (Get-RunningSweeply) {
                throw 'Sweeply, sweeply-mcp or sweeply-elevate is running from the installation folder. Close Sweeply (and any AI app using sweeply-mcp), then run the installer again.'
            }
            New-SweeplyShortcut $newLink
            [IO.Directory]::CreateDirectory($backup) | Out-Null
            $backupCreated = $true
            Assert-PlainPath $backup
            foreach ($name in $payload) {
                $current = Join-Path $program $name
                Assert-PlainPath $current
                if (Test-Path -LiteralPath $current -PathType Leaf) {
                    [IO.File]::Move($current, (Join-Path $backup $name))
                    $moved.Add($name)
                }
                [IO.File]::Move((Join-Path $staging $name), $current)
                $placed.Add($name)
            }
            New-Item -ItemType Directory -Force -Path $startMenu | Out-Null
            Assert-PlainPath $startMenu
            if (Test-Path -LiteralPath $link -PathType Leaf) {
                [IO.File]::Move($link, $linkBackup)
                $linkMoved = $true
            }
            [IO.File]::Move($newLink, $link)
            $linkPlaced = $true
            $registryTouched = $true
            Set-Registration $version
            $succeeded = $true
        } catch {
            $failure = $_
            # Put the previous files, shortcut and registration back. Keep going on each step so
            # one failure does not leave the rest half-replaced.
            $problems = @()
            for ($n = $placed.Count - 1; $n -ge 0; $n--) {
                try { [IO.File]::Move((Join-Path $program $placed[$n]), (Join-Path $staging $placed[$n])) } catch { $problems += $_.Exception.Message }
            }
            foreach ($name in $moved) {
                try { [IO.File]::Move((Join-Path $backup $name), (Join-Path $program $name)) } catch { $problems += $_.Exception.Message }
            }
            try {
                if ($linkPlaced) { [IO.File]::Move($link, $newLink) }
                if ($linkMoved) { [IO.File]::Move($linkBackup, $link) }
            } catch { $problems += $_.Exception.Message }
            if ($registryTouched) { try {
                foreach ($property in $properties) {
                    $value = $previous.$property
                    if ($null -ne $value) { Set-ItemProperty -LiteralPath $key -Name $property -Value $value }
                    elseif ($null -ne (Get-ItemProperty -LiteralPath $key).$property) { Remove-ItemProperty -LiteralPath $key -Name $property }
                }
            } catch { $problems += $_.Exception.Message } }
            if ($problems) {
                throw "Sweeply upgrade failed and could not be fully rolled back ($($failure.Exception.Message)). Previous files are kept in $backup. Rollback errors: $($problems -join ' | ')"
            }
            throw $failure
        } finally {
            # Staged leftovers are the new files (after a failure) or nothing (after success).
            foreach ($name in @($payload) + @('Sweeply.lnk')) { Remove-OwnedFile (Join-Path $staging $name) }
            Remove-EmptyDirectory $staging
            if ($backupCreated) {
                # Old files are deleted only after the new ones are in place.
                if ($succeeded) { foreach ($name in @($payload) + @('Sweeply.lnk')) { Remove-OwnedFile (Join-Path $backup $name) } }
                Remove-EmptyDirectory $backup
            }
        }
    }
    [pscustomobject]@{
        InstallationRoot = $root
        Application = $app
        Shortcut = $link
        RegistryKey = $key
        UninstallScript = $installedScript
        Upgraded = $upgrade
        Version = (Get-ItemProperty -LiteralPath $key).DisplayVersion
    }
} finally { $stream.Dispose() }
