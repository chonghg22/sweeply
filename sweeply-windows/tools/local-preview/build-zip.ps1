[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$OutputDirectory,

    [switch]$Fixture,
    [switch]$ManagedMcp
)

$ErrorActionPreference = 'Stop'
if ($ManagedMcp -and !$Fixture) { throw 'The first preview requires NativeAOT MCP.' }
$out = [IO.Path]::GetFullPath($OutputDirectory)
$name = if ($Fixture) { 'Sweeply-windows-x64-local-fixture.zip' } else { 'Sweeply-windows-x64-preview.zip' }
$zip = Join-Path $out $name
if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath ($zip + '.sha256'))) {
    throw 'Use an output directory without a previous preview ZIP.'
}
$app = Join-Path $out 'app-publish'
$mcp = Join-Path $out 'mcp-publish'
if (Test-Path -LiteralPath $app) { throw 'Use a fresh package output directory.' }
$windows = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
Push-Location -LiteralPath $windows
try {
    $appFlags = @()
    if ($Fixture) { $appFlags += '-p:SweeplyPreviewFixture=true' }
    dotnet publish src/Sweeply.App -p:PublishProfile=win-x64 -o $app @appFlags
    if ($LASTEXITCODE -ne 0) { throw "Sweeply.exe publish failed ($LASTEXITCODE)." }

    $flags = @()
    if ($ManagedMcp) {
        $flags = @(
            '-p:PublishAot=false', '-p:SelfContained=true', '-p:PublishSingleFile=true',
            '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
            '-p:DebugType=embedded'
        )
    }
    dotnet publish src/Sweeply.Mcp -c Release -r win-x64 -o $mcp @flags
    if ($LASTEXITCODE -ne 0) { throw "MCP publish failed ($LASTEXITCODE)." }

    # 관리자 도우미(NativeAOT, 창 없음): Sweeply.exe가 같은 폴더에서만 찾고, 도우미도 같은 폴더의 부모만 받아 준다
    $elevate = Join-Path $out 'elevate-publish'
    $elevateFlags = @()
    if ($ManagedMcp) { $elevateFlags = $flags }
    dotnet publish src/Sweeply.Elevate -c Release -r win-x64 -o $elevate @elevateFlags
    if ($LASTEXITCODE -ne 0) { throw "sweeply-elevate.exe publish failed ($LASTEXITCODE)." }

    $payload = @((Join-Path $app 'Sweeply.exe'), (Join-Path $mcp 'sweeply-mcp.exe'), (Join-Path $elevate 'sweeply-elevate.exe'))
    if (!$Fixture) { Copy-Item -LiteralPath (Join-Path $windows 'install.ps1') -Destination $out }
    Compress-Archive -LiteralPath $payload -DestinationPath $zip -CompressionLevel Fastest
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  $(Split-Path $zip -Leaf)" | Set-Content -LiteralPath ($zip + '.sha256') -Encoding ASCII
    [pscustomobject]@{ Archive = $zip; Sha256 = $hash; Fixture = $Fixture.IsPresent; ManagedMcp = $ManagedMcp.IsPresent }
} finally { Pop-Location }
