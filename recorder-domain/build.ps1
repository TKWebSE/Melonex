$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force $out | Out-Null
& $csc /nologo /checked+ /warnaserror+ /target:library "/out:$out\Recorder.dll" "$PSScriptRoot\Take.cs"
if ($LASTEXITCODE) { throw 'Recorder build failed' }
& $csc /nologo /checked+ /warnaserror+ "/reference:$out\Recorder.dll" "/out:$out\Checks.exe" "$PSScriptRoot\Tests.cs"
if ($LASTEXITCODE) { throw 'Test build failed' }
& "$out\Checks.exe"
if ($LASTEXITCODE) { throw 'Tests failed' }
