param([switch]$Device,[switch]$InstallSdk,[switch]$Offline)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$tools = Join-Path (Split-Path $PSScriptRoot) out
$env:DOTNET_CLI_HOME = "$tools\home"
$env:NUGET_PACKAGES = "$tools\packages"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_ROOT = "$tools\sdk"
$dotnet = "$env:DOTNET_ROOT\dotnet.exe"
if (!(Test-Path $dotnet)) {
    if (!$InstallSdk -or $Offline) { throw 'Local SDK missing. Run build.ps1 -InstallSdk first.' }
    New-Item -ItemType Directory -Force $tools | Out-Null
    $zip = "$tools\dotnet-sdk-10.0.405.zip"
    $sha = '0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282'
    curl.exe -fsSL https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-win-x64.zip -o $zip
    if ($LASTEXITCODE -or (Get-FileHash $zip -Algorithm SHA512).Hash -ne $sha) { throw 'SDK digest mismatch' }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$env:DOTNET_ROOT)
}
if (!$Offline) {
    & $dotnet restore --locked-mode --configfile NuGet.Config
    if ($LASTEXITCODE) { throw 'Locked restore failed' }
}
& $dotnet build --no-restore -c Release
if ($LASTEXITCODE) { throw 'Build failed' }
$app = 'bin\Release\net10.0-windows\DTM15'
$mode = if ($Device) { '--test-device' } else { '--test' }
& $dotnet "$app.dll" $mode
if ($LASTEXITCODE) { throw 'M1.5 tests failed' }
$p = Start-Process "$app.exe" -ArgumentList '--smoke' -PassThru -WindowStyle Hidden
if (!$p.WaitForExit(15000) -or $p.ExitCode -ne 0) { throw 'Startup failed' }
Write-Host 'PASS DTM15.exe'
