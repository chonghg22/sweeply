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

    # Sweeply.exe에는 바로 위에서 만든 도우미의 SHA-256이 들어간다(앱은 해시가 같은 도우미만 UAC로 띄운다). 그래서 앱을 마지막에 만든다
    $helper = Join-Path $elevate 'sweeply-elevate.exe'
    $appFlags = @("-p:SweeplyHelperPath=$helper")
    if ($Fixture) { $appFlags += '-p:SweeplyPreviewFixture=true' }
    dotnet publish src/Sweeply.App -p:PublishProfile=win-x64 -o $app @appFlags
    if ($LASTEXITCODE -ne 0) { throw "Sweeply.exe publish failed ($LASTEXITCODE)." }

    $payload = @((Join-Path $app 'Sweeply.exe'), (Join-Path $mcp 'sweeply-mcp.exe'), (Join-Path $elevate 'sweeply-elevate.exe'))
    # ZIP에 넣을 세 파일을 한 폴더에 두고 짝이 맞는지 확인한다(UAC · 창 없음)
    $pair = Join-Path $out 'pair-check'
    New-Item -ItemType Directory -Path $pair | Out-Null
    Copy-Item -LiteralPath $payload -Destination $pair
    $check = Start-Process -FilePath (Join-Path $pair 'Sweeply.exe') -ArgumentList '--check-helper' -PassThru -Wait
    if ($check.ExitCode -ne 0) { throw "Sweeply.exe does not match sweeply-elevate.exe ($($check.ExitCode))." }
    if (!$Fixture) { Copy-Item -LiteralPath (Join-Path $windows 'install.ps1') -Destination $out }
    Compress-Archive -LiteralPath $payload -DestinationPath $zip -CompressionLevel Fastest
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  $(Split-Path $zip -Leaf)" | Set-Content -LiteralPath ($zip + '.sha256') -Encoding ASCII
    [pscustomobject]@{ Archive = $zip; Sha256 = $hash; Fixture = $Fixture.IsPresent; ManagedMcp = $ManagedMcp.IsPresent }
} finally { Pop-Location }
