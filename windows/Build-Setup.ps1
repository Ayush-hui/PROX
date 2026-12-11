param(
    [ValidateSet('x64', 'arm64')]
    [string[]] $Architecture = @('x64', 'arm64'),
    [string] $Dotnet = 'dotnet',
    [ValidatePattern('^v?\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$')]
    [string] $Version = '0.0.0'
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $repo 'dist'
if (!(Test-Path -LiteralPath (Join-Path $dist 'index.html') -PathType Leaf)) {
    throw 'Run bun run build before building PROX Setup.'
}

$bootstrapper = Join-Path ([IO.Path]::GetTempPath()) "PROX-WebView2-$([guid]::NewGuid().ToString('N')).exe"
try {
    Invoke-WebRequest -UseBasicParsing -Uri 'https://go.microsoft.com/fwlink/p/?LinkId=2124703' -OutFile $bootstrapper
    $signature = Get-AuthenticodeSignature -LiteralPath $bootstrapper
    if ($signature.Status -ne 'Valid' -or
        $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -ne 'Microsoft Corporation') {
        throw 'The Microsoft WebView2 bootstrapper signature could not be verified.'
    }

    $bundle = @('-c', 'Release', '--self-contained', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', "-p:Version=$($Version.TrimStart('v'))")
    foreach ($arch in $Architecture) {
        $rid = "win-$arch"
        $launcher = Join-Path $PSScriptRoot "PROX/bin/Release/net10.0-windows/$rid/publish/PROX.exe"
        $setup = Join-Path $PSScriptRoot "PROX.Setup/bin/Release/net10.0-windows/$rid/publish/PROX.Setup.exe"
        & $Dotnet publish (Join-Path $PSScriptRoot 'PROX') @bundle -r $rid
        if ($LASTEXITCODE -ne 0) { throw "PROX $arch publish failed." }
        & $Dotnet publish (Join-Path $PSScriptRoot 'PROX.Setup') @bundle -r $rid `
            -p:EnableCompressionInSingleFile=true "-p:ProxLauncher=$launcher" "-p:WebViewBootstrapper=$bootstrapper"
        if ($LASTEXITCODE -ne 0) { throw "PROX Setup $arch publish failed." }
        Copy-Item -LiteralPath $setup -Destination (Join-Path $dist "PROX-Setup-$arch.exe")
    }
}
finally {
    if (Test-Path -LiteralPath $bootstrapper) { Remove-Item -LiteralPath $bootstrapper }
}
