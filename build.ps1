$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force out | Out-Null
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /platform:x64 /optimize+ /win32icon:assets\Melonex.ico /resource:assets\Melonex.ico,Melonex.ico /target:winexe /out:out\DTM.exe Engine.cs Project.cs Player.cs Studio.cs Ui.cs
if ($LASTEXITCODE) { throw 'Build failed' }
& $csc /nologo /platform:x64 /optimize+ /win32icon:assets\Melonex.ico /resource:assets\Melonex.ico,Melonex.ico /main:Tests /out:out\Tests.exe *.cs
if ($LASTEXITCODE) { throw 'Test build failed' }
& .\out\Tests.exe
if ($LASTEXITCODE) { throw 'Tests failed' }
$smoke = Start-Process .\out\DTM.exe -ArgumentList '--smoke' -WindowStyle Hidden -PassThru
if (!$smoke.WaitForExit(15000) -or $smoke.ExitCode -ne 0) { throw 'Startup failed' }
Write-Host 'PASS DTM.exe startup and shutdown'
