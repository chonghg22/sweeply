[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$OutputDirectory,

    [switch]$ManagedMcp
)

$ErrorActionPreference = 'Stop'
$out = [IO.Path]::GetFullPath($OutputDirectory)
$zip = Join-Path $out 'Sweeply-windows-x64-local-fixture.zip'
if ((Test-Path -LiteralPath $zip) -or (Test-Path -LiteralPath ($zip + '.sha256'))) {
    throw 'Use an output directory without a previous preview ZIP.'
}
$app = Join-Path $out 'app-publish'
$mcp = Join-Path $out 'mcp-publish'
$windows = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
Push-Location -LiteralPath $windows
try {
    dotnet publish src/Sweeply.App -p:PublishProfile=win-x64 -p:SweeplyPreviewFixture=true -o $app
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

    $payload = @((Join-Path $app 'Sweeply.exe'), (Join-Path $mcp 'sweeply-mcp.exe'))
    Compress-Archive -LiteralPath $payload -DestinationPath $zip -CompressionLevel Fastest
    $hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  $(Split-Path $zip -Leaf)" | Set-Content -LiteralPath ($zip + '.sha256') -Encoding ASCII
    [pscustomobject]@{ Archive = $zip; Sha256 = $hash; ManagedMcp = $ManagedMcp.IsPresent }
} finally { Pop-Location }
