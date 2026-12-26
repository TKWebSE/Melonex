$ErrorActionPreference = 'Stop'
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force $out | Out-Null
& $csc /nologo /checked+ /warnaserror+ /target:library "/out:$out\ClipDomain.dll" "$PSScriptRoot\Timeline.cs"
if ($LASTEXITCODE) { throw 'Library build failed' }
& $csc /nologo /checked+ /warnaserror+ "/reference:$out\ClipDomain.dll" "/out:$out\ClipTests.exe" "$PSScriptRoot\Tests.cs"
if ($LASTEXITCODE) { throw 'Test build failed' }
& "$out\ClipTests.exe"
if ($LASTEXITCODE) { throw 'Tests failed' }
