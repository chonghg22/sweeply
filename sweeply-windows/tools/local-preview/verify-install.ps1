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
$bad=[Guid]::NewGuid()
try { & $script -Archive $zip -Sha256 ('0'*64) -PreviewId $bad; throw 'Bad hash was accepted' }
catch { if($_.Exception.Message -ne 'ZIP SHA-256 mismatch.'){ throw } }
if(Test-Path (Join-Path ([IO.Path]::GetTempPath()) ('sweeply-preview-install-' + $bad.ToString('N')))){throw 'Invalid hash wrote a fixture root'}
$id=[Guid]::NewGuid()
$i=& $script -Archive $zip -Sha256 $hash -PreviewId $id
$i | Format-List | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8
$id.ToString('N') | Set-Content -LiteralPath (Join-Path $d 'installation-id.txt') -Encoding ascii
try {
    $shadow=Join-Path $i.InstallationRoot 'Fixtures'
    New-Item -ItemType Directory -Path $shadow | Out-Null
    $uninstaller=Join-Path $PSScriptRoot '../../tests/Sweeply.FakeUninstaller/bin/Release/net10.0-windows10.0.19041.0'
    if (!(Test-Path -LiteralPath (Join-Path $uninstaller 'Sweeply.FakeUninstaller.exe') -PathType Leaf)) { throw 'Build tests/Sweeply.FakeUninstaller in Release first.' }
    Get-ChildItem -LiteralPath $uninstaller -File | Where-Object Name -Match '^Sweeply\.FakeUninstaller\.(exe|dll|deps\.json|runtimeconfig\.json)$' | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $shadow
    }
    $link=(New-Object -ComObject WScript.Shell).CreateShortcut($i.Shortcut)
    if($link.TargetPath -ne $i.Application -or $link.Arguments -ne ('--page apps --fixture-id ' + $id.ToString('N'))){throw 'Fixture shortcut does not point to the installed app'}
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
    $mcp=Join-Path (Split-Path -Path $i.Application -Parent) 'sweeply-mcp.exe'
    & $mcp --check | Out-File (Join-Path $d 'installed-mcp-check.log') -Encoding utf8
    if($LASTEXITCODE -ne 0){throw 'Installed MCP --check failed'}
} finally {
    & $i.UninstallScript -PreviewId $id -Uninstall | Format-List | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
}
if((Test-Path -LiteralPath $i.Application) -or (Test-Path -LiteralPath $mcp) -or (Test-Path -LiteralPath $i.Shortcut) -or (Test-Path -LiteralPath $i.RegistryKey) -or (Test-Path -LiteralPath $i.UninstallScript)){throw 'Preview uninstall left a package component'}
'Hash rejection, verified fixture shortcut, app exit 0, installed MCP --check, installed uninstaller: PASS' | Out-File -LiteralPath (Join-Path $d 'installation.log') -Encoding utf8 -Append
