[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string]$Archive,
    [Parameter(Mandatory)] [ValidatePattern('^[0-9a-fA-F]{64}$')] [string]$Sha256,
    [Parameter(Mandatory)] [string]$EvidenceDirectory
)

$ErrorActionPreference='Stop'
$d=[IO.Path]::GetFullPath($EvidenceDirectory)
New-Item -ItemType Directory -Force -Path $d | Out-Null
$script=Join-Path $PSScriptRoot '../../install.ps1'
$zip=(Get-Item -LiteralPath $Archive).FullName
$hash=$Sha256
$powershell=Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
$zone="[ZoneTransfer]`r`nZoneId=3`r`n"

function Test-Zone([string]$Path) {
    [bool](Get-Item -LiteralPath $Path -Stream * | Where-Object Stream -eq 'Zone.Identifier')
}

# Run a command line the way Settings does: a new process without the inherited
# PSExecutionPolicyPreference (Process scope) override.
function Invoke-CleanProcess([string]$CommandLine) {
    if ($CommandLine -notmatch '^"([^"]+)"\s+(.+)$') { throw "Unexpected command line: $CommandLine" }
    $psi=[Diagnostics.ProcessStartInfo]::new($Matches[1], $Matches[2])
    $psi.UseShellExecute=$false
    $psi.RedirectStandardOutput=$true
    $psi.RedirectStandardError=$true
    $psi.EnvironmentVariables.Remove('PSExecutionPolicyPreference')
    $p=[Diagnostics.Process]::Start($psi)
    try {
        $stdout=$p.StandardOutput.ReadToEndAsync()
        $stderr=$p.StandardError.ReadToEnd()
        if(!$p.WaitForExit(60000)){ $p.Kill(); throw "Timed out: $CommandLine" }
        [pscustomobject]@{ ExitCode=$p.ExitCode; Output=$stdout.Result + $stderr }
    } finally { $p.Dispose() }
}

# Windows PowerShell CurrentUser execution policy. Group Policy scopes must be
# undefined so that the temporary Restricted value is the effective policy.
$policyKey='HKCU:\Software\Microsoft\PowerShell\1\ShellIds\Microsoft.PowerShell'
function Set-UserPolicy([AllowNull()][string]$Value) {
    if ($Value) {
        if(!(Test-Path -LiteralPath $policyKey)){ New-Item -Path $policyKey -Force | Out-Null }
        Set-ItemProperty -LiteralPath $policyKey -Name ExecutionPolicy -Value $Value
    } elseif ((Test-Path -LiteralPath $policyKey) -and ($null -ne (Get-ItemProperty -LiteralPath $policyKey).ExecutionPolicy)) {
        Remove-ItemProperty -LiteralPath $policyKey -Name ExecutionPolicy
    }
}

# (a) The registered UninstallString must work where scripts are disabled.
function Invoke-RegisteredUninstall($Installation, [Guid]$Id) {
    $command=(Get-ItemProperty -LiteralPath $Installation.RegistryKey).UninstallString
    $expected='"{0}" -NoProfile -ExecutionPolicy Bypass -File "{1}" -Uninstall -PreviewId {2}' -f $powershell, $Installation.UninstallScript, $Id.ToString('N')
    if($command -cne $expected){ throw "Unexpected UninstallString: $command" }
    $prior=if(Test-Path -LiteralPath $policyKey){ (Get-ItemProperty -LiteralPath $policyKey).ExecutionPolicy }
    Set-UserPolicy 'Restricted'
    try {
        $probe=Invoke-CleanProcess ('"{0}" -NoProfile -NonInteractive -Command "(Get-ExecutionPolicy).ToString()"' -f $powershell)
        if($probe.Output.Trim() -ne 'Restricted'){ throw "A clean powershell.exe did not run with Restricted policy: $($probe.Output.Trim())" }
        $legacy=Invoke-CleanProcess ('"{0}" -NoProfile -NonInteractive -File "{1}" -Uninstall -PreviewId {2}' -f $powershell, $Installation.UninstallScript, [Guid]::NewGuid().ToString('N'))
        if($legacy.ExitCode -eq 0 -or $legacy.Output -notmatch 'UnauthorizedAccess'){ throw "Restricted policy did not block the script without Bypass: $($legacy.Output)" }
        $run=Invoke-CleanProcess $command
        "Registered UninstallString under Restricted policy (exit $($run.ExitCode)):`r`n$($run.Output)"
        if($run.ExitCode -ne 0){ throw "Registered UninstallString failed under Restricted policy: $($run.Output)" }
    } finally { Set-UserPolicy $prior }
}

$machine=Get-ExecutionPolicy -Scope MachinePolicy
$user=Get-ExecutionPolicy -Scope UserPolicy
if($machine -ne 'Undefined' -or $user -ne 'Undefined'){ throw 'Group Policy sets the PowerShell execution policy; the Restricted uninstall check cannot run here.' }

# (b) Install from copies that carry the Mark of the Web, as a browser download does.
$download=Join-Path $d 'download'
if(Test-Path -LiteralPath $download){ throw 'Use an evidence directory without a previous download folder.' }
New-Item -ItemType Directory -Path $download | Out-Null
Copy-Item -LiteralPath $script -Destination $download
Copy-Item -LiteralPath $zip -Destination $download
$script=Join-Path $download 'install.ps1'
$zip=Join-Path $download (Split-Path -Path $zip -Leaf)
foreach($f in $script,$zip){
    Set-Content -LiteralPath $f -Stream Zone.Identifier -Value $zone -NoNewline
    if(!(Test-Zone $f)){ throw "Could not mark $f as downloaded" }
}
$bad=[Guid]::NewGuid()
try { & $script -Archive $zip -Sha256 ('0'*64) -PreviewId $bad; throw 'Bad hash was accepted' }
catch { if($_.Exception.Message -ne 'ZIP SHA-256 mismatch.'){ throw } }
if(Test-Path (Join-Path ([IO.Path]::GetTempPath()) ('sweeply-preview-install-' + $bad.ToString('N')))){throw 'Invalid hash wrote a fixture root'}
# (c) Upgrade. An older preview is installed first, then the same command with the new ZIP
# replaces it in place. The old package has placeholder executables and an older install.ps1.
$old=Join-Path $d 'old'
New-Item -ItemType Directory -Path (Join-Path $old 'payload') | Out-Null
$oldScript=Join-Path $old 'install.ps1'
[IO.File]::WriteAllText($oldScript, [IO.File]::ReadAllText($script) + "`r`n# previous preview`r`n", [Text.UTF8Encoding]::new($true))
foreach($n in 'Sweeply.exe','sweeply-mcp.exe','sweeply-elevate.exe'){ [IO.File]::WriteAllText((Join-Path $old "payload\$n"), "previous $n") }
$oldZip=Join-Path $old 'Sweeply-old.zip'
Compress-Archive -Path (Join-Path $old 'payload\*') -DestinationPath $oldZip
$oldHash=(Get-FileHash -LiteralPath $oldZip -Algorithm SHA256).Hash
$expected=Join-Path $d 'expected'
Expand-Archive -LiteralPath $zip -DestinationPath $expected
Copy-Item -LiteralPath $script -Destination $expected
$version=[IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../../VERSION')).Trim()
$preview=([xml][IO.File]::ReadAllText((Join-Path $PSScriptRoot '../../Directory.Build.props'))).SelectSingleNode('//SweeplyPreview')
if($preview -and $preview.InnerText){ $version += '-' + $preview.InnerText }
$id=[Guid]::NewGuid()
$id.ToString('N') | Set-Content -LiteralPath (Join-Path $d 'installation-id.txt') -Encoding ascii
$i=& $oldScript -Archive $oldZip -Sha256 $oldHash -PreviewId $id
$i | Format-List | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8
$program=Split-Path -Path $i.Application -Parent
$programs=Split-Path -Path $program -Parent
$mcp=Join-Path $program 'sweeply-mcp.exe'
$settings=Join-Path $i.InstallationRoot 'LocalAppData\Sweeply\settings.json'
$uninstalled=$false
$server=$null

function Get-Payload { Get-ChildItem -LiteralPath $program -Force | Sort-Object Name | ForEach-Object { '{0} {1}' -f $_.Name, (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } }
function Assert-NoStaging { if(Get-ChildItem -LiteralPath $programs -Force -Filter '.Sweeply-*'){ throw 'Upgrade left a staging or backup folder' } }
function Assert-Refused([string]$Pattern, [string]$Case) {
    $before=Get-Payload
    $beforeKey=Get-ItemProperty -LiteralPath $i.RegistryKey | Out-String
    try { & $script -Archive $oldZip -Sha256 $oldHash -PreviewId $id | Out-Null; throw "$Case was accepted" }
    catch { if($_.Exception.Message -notmatch $Pattern){ throw } }
    if(Compare-Object @($before) @(Get-Payload)){ throw "$Case changed the installed files" }
    if((Get-ItemProperty -LiteralPath $i.RegistryKey | Out-String) -ne $beforeKey){ throw "$Case changed the registry record" }
    Assert-NoStaging
    "$Case refused: PASS"
}

try {
    if($i.Upgraded -or $null -ne $i.Version){ throw 'The old placeholder installation reported an upgrade or a version' }
    New-Item -ItemType Directory -Force -Path (Split-Path -Path $settings -Parent) | Out-Null
    '{"keep":true}' | Set-Content -LiteralPath $settings -Encoding ascii
    $settingsHash=(Get-FileHash -LiteralPath $settings).Hash

    $i=& $script -Archive $zip -Sha256 $hash -PreviewId $id
    $i | Format-List | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
    if(!$i.Upgraded){ throw 'The second installation did not report an upgrade' }
    foreach($n in 'Sweeply.exe','sweeply-mcp.exe','sweeply-elevate.exe','install.ps1'){
        if((Get-FileHash -LiteralPath (Join-Path $program $n)).Hash -ne (Get-FileHash -LiteralPath (Join-Path $expected $n)).Hash){ throw "Upgrade did not replace $n" }
    }
    $names=@(Get-ChildItem -LiteralPath $program -Force | Sort-Object Name | ForEach-Object Name) -join ','
    $wanted=@('install.ps1','Sweeply.exe','sweeply-elevate.exe','sweeply-mcp.exe' | Sort-Object) -join ','
    if($names -ne $wanted){ throw "Unexpected installation folder after upgrade: $names" }
    $record=Get-ItemProperty -LiteralPath $i.RegistryKey
    if($record.DisplayVersion -cne $version -or $i.Version -cne $version){ throw "DisplayVersion is '$($record.DisplayVersion)', expected $version" }
    if($record.InstallLocation -cne $program -or $record.DisplayName -cne 'Sweeply (local test)'){ throw 'Registry record was not refreshed' }
    if((Get-FileHash -LiteralPath $settings).Hash -ne $settingsHash){ throw 'Upgrade changed user settings' }
    Assert-NoStaging
    "Upgrade from placeholder files to $version`: PASS" | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append

    # A file the installer cannot move rolls every replaced file back.
    $lock=[IO.File]::Open((Join-Path $program 'install.ps1'), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try { Assert-Refused 'process cannot access|being used' 'Upgrade with a locked file (rollback)' | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append }
    finally { $lock.Dispose() }

    # A running sweeply-mcp.exe from the installation folder blocks the upgrade; it is not stopped.
    $psi=[Diagnostics.ProcessStartInfo]::new($mcp)
    $psi.UseShellExecute=$false
    $psi.RedirectStandardInput=$true
    $psi.RedirectStandardOutput=$true
    $psi.EnvironmentVariables['DOTNET_BUNDLE_EXTRACT_BASE_DIR']=Join-Path $i.InstallationRoot 'BundleCache'
    $server=[Diagnostics.Process]::Start($psi)
    Start-Sleep -Seconds 2
    if($server.HasExited){ throw "sweeply-mcp.exe exited early ($($server.ExitCode))" }
    Assert-Refused 'Close Sweeply' 'Upgrade while sweeply-mcp.exe runs' | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
    if($server.HasExited){ throw 'The installer stopped the running sweeply-mcp.exe' }
    $server.StandardInput.Close()
    if(!$server.WaitForExit(15000)){ throw 'sweeply-mcp.exe did not exit after stdin closed' }
    $server.Dispose(); $server=$null

    # An unknown file in the installation folder means it is not ours to replace.
    $stray=Join-Path $program 'notes.txt'
    'user note' | Set-Content -LiteralPath $stray -Encoding ascii
    Assert-Refused 'Remove the previous installation first' 'Upgrade with an unknown file' | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
    if(!(Test-Path -LiteralPath $stray)){ throw 'The installer removed an unknown file' }
    Remove-Item -LiteralPath $stray

    foreach($f in $i.UninstallScript,$i.Application,$mcp){
        if(Test-Zone $f){ throw "Installed file kept the Mark of the Web: $f" }
    }
    if(!(Test-Zone $script) -or !(Test-Zone $zip)){ throw 'The downloaded copies lost their Mark of the Web' }
    $shadow=Join-Path $i.InstallationRoot 'Fixtures'
    New-Item -ItemType Directory -Path $shadow | Out-Null
    $uninstaller=Join-Path $PSScriptRoot '../../tests/Sweeply.FakeUninstaller/bin/Release/net10.0-windows10.0.19041.0'
    if (!(Test-Path -LiteralPath (Join-Path $uninstaller 'Sweeply.FakeUninstaller.exe') -PathType Leaf)) { throw 'Build tests/Sweeply.FakeUninstaller in Release first.' }
    Get-ChildItem -LiteralPath $uninstaller -File | Where-Object Name -Match '^Sweeply\.FakeUninstaller\.(exe|dll|deps\.json|runtimeconfig\.json)$' | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $shadow
    }
    $link=(New-Object -ComObject WScript.Shell).CreateShortcut($i.Shortcut)
    if($link.TargetPath -ne $i.Application -or $link.Arguments -ne ('--page apps --fixture-id ' + $id.ToString('N'))){throw 'Fixture shortcut does not point to the installed app'}
    if($link.IconLocation -ne ($i.Application + ',0')){throw "Fixture shortcut icon does not come from the installed app: $($link.IconLocation)"}
    $displayIcon=(Get-ItemProperty -LiteralPath $i.RegistryKey).DisplayIcon
    if($displayIcon -cne ($i.Application + ',0')){throw "Registered DisplayIcon does not point to the installed app: $displayIcon"}
    # Sweeply.exe and sweeply-mcp.exe must carry an icon resource (otherwise both point at a blank default icon).
    Add-Type -Namespace SweeplyVerify -Name Shell -MemberDefinition '[DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern uint ExtractIconExW(string file, int index, IntPtr[] large, IntPtr[] small, uint count);'
    foreach($f in $i.Application,$mcp){ if([SweeplyVerify.Shell]::ExtractIconExW($f, -1, $null, $null, 0) -lt 1){throw "Installed file has no icon resource: $f"} }
    $extract=$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR
    try {
        $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR=Join-Path $i.InstallationRoot 'BundleCache'
        $proc=Start-Process -FilePath $link.TargetPath -ArgumentList ($link.Arguments + ' --theme light') -PassThru
    } finally { $env:DOTNET_BUNDLE_EXTRACT_BASE_DIR=$extract }
    if(!$proc.WaitForExit(45000)){ Stop-Process -Id $proc.Id; throw 'Installed app fixture timed out' }
    Get-ChildItem -LiteralPath $i.InstallationRoot -File | Where-Object {$_.Name -match '^(0[1-5]-|ui-result\.txt$|registry-fixture\.reg$)'} | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $d
    }
    $log=Join-Path $i.InstallationRoot 'ui-result.txt'
    if(Test-Path $log){Get-Content $log -Encoding UTF8}
    if($proc.ExitCode -ne 0){throw "Installed app exited $($proc.ExitCode)"}
    & $mcp --check | Out-File (Join-Path $d 'installed-mcp-check.log') -Encoding utf8
    if($LASTEXITCODE -ne 0){throw 'Installed MCP --check failed'}
    Invoke-RegisteredUninstall $i $id | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
    $uninstalled=$true
} finally {
    if($server){ if(!$server.HasExited){ $server.Kill() }; $server.Dispose() }
    if(!$uninstalled -and (Test-Path -LiteralPath $i.UninstallScript)){
        & $i.UninstallScript -PreviewId $id -Uninstall | Format-List | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
    }
}
if((Test-Path -LiteralPath $i.Application) -or (Test-Path -LiteralPath $mcp) -or (Test-Path -LiteralPath $i.Shortcut) -or (Test-Path -LiteralPath $i.RegistryKey) -or (Test-Path -LiteralPath $i.UninstallScript)){throw 'Preview uninstall left a package component'}
if((Test-Path -LiteralPath $program) -or (Test-Path -LiteralPath (Split-Path -Path $i.RegistryKey -Parent))){throw 'Preview uninstall left the installation folder or registry key'}
Assert-NoStaging
if((Get-FileHash -LiteralPath $settings).Hash -ne $settingsHash){throw 'Uninstall changed user settings'}
'Hash rejection, upgrade (replace, DisplayVersion, rollback, running and unknown-file refusal), MOTW cleared on installed files, verified fixture shortcut and icons, app exit 0, installed MCP --check, registered UninstallString under Restricted policy: PASS' | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
