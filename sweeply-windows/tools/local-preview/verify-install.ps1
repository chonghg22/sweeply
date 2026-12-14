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
$id=[Guid]::NewGuid()
$i=& $script -Archive $zip -Sha256 $hash -PreviewId $id
$i | Format-List | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8
$id.ToString('N') | Set-Content -LiteralPath (Join-Path $d 'installation-id.txt') -Encoding ascii
$uninstalled=$false
$mcp=Join-Path (Split-Path -Path $i.Application -Parent) 'sweeply-mcp.exe'
try {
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
    if(!$uninstalled -and (Test-Path -LiteralPath $i.UninstallScript)){
        & $i.UninstallScript -PreviewId $id -Uninstall | Format-List | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
    }
}
if((Test-Path -LiteralPath $i.Application) -or (Test-Path -LiteralPath $mcp) -or (Test-Path -LiteralPath $i.Shortcut) -or (Test-Path -LiteralPath $i.RegistryKey) -or (Test-Path -LiteralPath $i.UninstallScript)){throw 'Preview uninstall left a package component'}
'Hash rejection, MOTW cleared on installed files, verified fixture shortcut and icons, app exit 0, installed MCP --check, registered UninstallString under Restricted policy: PASS' | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
