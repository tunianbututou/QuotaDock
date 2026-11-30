param([switch]$SkipTests, [switch]$SkipPublish, [switch]$LiveTest)
$ErrorActionPreference = 'Stop'
$qdRoot = Split-Path -Parent $PSScriptRoot
$qdSdk = Join-Path $qdRoot '.tools/dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $qdSdk)) {
    $qdInstalled = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($qdInstalled -and ((& $qdInstalled.Source --list-sdks) -match '^10\.')) { $qdSdk = $qdInstalled.Source }
    else { throw 'Install the .NET 10 SDK, or place it in .tools/dotnet. See Windows/README.md.' }
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Push-Location $qdRoot
try {
    function Invoke-QdDotnet {
        & $qdSdk @args
        if ($LASTEXITCODE -ne 0) { throw "dotnet failed (exit $LASTEXITCODE)." }
    }
    Invoke-QdDotnet build 'Windows/QuotaDock.Windows/QuotaDock.Windows.csproj' -c Release --nologo
    if (-not $SkipTests) {
        Invoke-QdDotnet run --project 'Windows/QuotaDock.Core.Tests' -c Release
        Invoke-QdDotnet run --project 'Windows/QuotaDock.Bridge.Tests' -c Release
        New-Item -ItemType Directory -Force -Path 'Windows/test-results' | Out-Null
        Invoke-QdDotnet 'Windows/QuotaDock.Windows/bin/Release/net10.0-windows/QuotaDock.dll' --self-test --output 'Windows/test-results/ui-tests.json'
        Get-Content -LiteralPath 'Windows/test-results/ui-tests.json'
    }
    if ($LiveTest) {
        Invoke-QdDotnet run --project 'Windows/QuotaDock.Bridge.Tests' -c Release -- --live
        Invoke-QdDotnet run --project 'Windows/QuotaDock.Bridge.Tests' -c Release -- --live-monitor
    }
    if (-not $SkipPublish) {
        Invoke-QdDotnet publish 'Windows/QuotaDock.Windows/QuotaDock.Windows.csproj' -c Release -r win-x64 --self-contained true '-p:PublishSingleFile=true' '-p:IncludeNativeLibrariesForSelfExtract=true' '-p:DebugType=None' -o 'Windows/artifacts/win-x64' --nologo
        Copy-Item -LiteralPath 'LICENSE' -Destination 'Windows/artifacts/win-x64/LICENSE.txt'
        Copy-Item -LiteralPath 'Windows/README.md' -Destination 'Windows/artifacts/win-x64/README.md'
        Copy-Item -LiteralPath 'Windows/PARITY.md' -Destination 'Windows/artifacts/win-x64/PARITY.md'
        Copy-Item -LiteralPath 'Windows/VALIDATION.md' -Destination 'Windows/artifacts/win-x64/VALIDATION.md'
        $qdPackageFiles=@('Windows/artifacts/win-x64/QuotaDock.exe','Windows/artifacts/win-x64/LICENSE.txt','Windows/artifacts/win-x64/README.md','Windows/artifacts/win-x64/PARITY.md','Windows/artifacts/win-x64/VALIDATION.md')
        Compress-Archive -LiteralPath $qdPackageFiles -DestinationPath 'Windows/artifacts/QuotaDock-2.0.0-windows-x64.zip' -Force
        Get-FileHash -LiteralPath 'Windows/artifacts/win-x64/QuotaDock.exe' -Algorithm SHA256
    }
} finally { Pop-Location }
