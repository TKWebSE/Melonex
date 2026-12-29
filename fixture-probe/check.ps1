#requires -Version 7.0
param([Parameter(Mandatory)][string]$SdkRoot)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$include = (Resolve-Path -LiteralPath $SdkRoot).Path
$rev = git -C "$include/pluginterfaces" rev-parse HEAD
if ($LASTEXITCODE -or $rev -ne '4f547e8e102b47de4a8b8aaf343c73b700786372') { throw 'Wrong SDK headers' }
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'MSVC x64 required' }
Import-Module "$vs\Common7\Tools\Microsoft.VisualStudio.DevShell.dll"
Enter-VsDevShell -VsInstallPath $vs -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64'
$root = [IO.Directory]::CreateTempSubdirectory('dtm-vst-').FullName
$parent = [IO.Directory]::CreateDirectory("$root\Long Parent Directory").FullName
$leaf = "fixture-" + [guid]::NewGuid().ToString('N')
$stage = [IO.Directory]::CreateDirectory("$parent\$leaf").FullName
Push-Location $stage
try {
    $flags = @('/nologo','/std:c++17','/EHsc','/MT','/O2','/DUNICODE','/D_UNICODE',"/I$include")
    cl.exe @flags /LD "$PSScriptRoot\silent.cpp" /link /OUT:Silent.vst3
    if ($LASTEXITCODE) { throw 'fixture build' }
    '101 RCDATA "Silent.vst3"' | Set-Content -Encoding ascii fixture.rc
    rc.exe /nologo fixture.rc
    if ($LASTEXITCODE) { throw 'resource build' }
    cl.exe @flags "$PSScriptRoot\worker.cpp" fixture.res advapi32.lib
    if ($LASTEXITCODE) { throw 'worker build' }
    cl.exe @flags "$PSScriptRoot\probe.cpp" userenv.lib advapi32.lib
    if ($LASTEXITCODE) { throw 'broker build' }

    $sid = .\probe.exe sid
    if ($LASTEXITCODE -or $sid -notmatch '^S-1-15-2-[0-9-]+$') { throw 'sandbox SID' }
    foreach ($item in @($stage,'worker.exe','Silent.vst3')) {
        icacls.exe $item /grant ("*" + $sid + ':(RX)')
        if ($LASTEXITCODE) { throw 'ACL' }
    }
    function Assert-Failure([string]$mode, [int]$expected) {
        $output = .\probe.exe $mode
        if ($LASTEXITCODE -ne $expected -or $null -ne $output) {
            throw "Unexpected $mode exit $LASTEXITCODE (expected $expected)"
        }
        Write-Host "PASS $mode rejected ($expected)"
    }
    Assert-Failure '..\other.vst3' 2
    Assert-Failure bad 35
    Assert-Failure identity 14
    Assert-Failure init 16
    Assert-Failure cleanup 40
    Assert-Failure crash 31
    Assert-Failure status 31
    $locked = .\probe.exe lock
    if ($LASTEXITCODE -or !($locked | ConvertFrom-Json).classes) { throw 'Sharing guard failed' }
    Write-Host 'PASS conflicting write and delete opens blocked'
    Assert-Failure hang 30
    $result = .\probe.exe
    if ($LASTEXITCODE) { throw "probe failed $LASTEXITCODE" }
    $result
    $data = $result | ConvertFrom-Json
    if ($data.classes.Count -ne 1 -or $data.classes[0].name -cne 'DTM Silent Fixture' -or
        $data.enabled -ne $false) { throw 'class list mismatch' }
    # Launch by the supplied spelling, not a provider-resolved PowerShell path.
    function Assert-Launch([string]$folder, [int]$expected, [string]$label) {
        $start = [Diagnostics.ProcessStartInfo]::new("$folder\probe.exe")
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $true
        $child = [Diagnostics.Process]::Start($start)
        try {
            $output = $child.StandardOutput.ReadToEnd().Trim()
            $child.WaitForExit()
            if ($child.ExitCode -ne $expected -or
                ($expected -eq 0 -and $output -cne $result) -or
                ($expected -ne 0 -and $output)) {
                throw "$label returned $($child.ExitCode) expected $expected"
            }
            Write-Host "PASS $label ($expected)"
        } finally { $child.Dispose() }
    }

    $alias = "$root\ancestor"
    [void](New-Item -ItemType Junction -Path $alias -Target $parent)
    try { Assert-Launch "$alias\$leaf" 0 'ancestor junction' }
    finally { [IO.Directory]::Delete($alias) }

    $direct = "$root\direct"
    [void](New-Item -ItemType Junction -Path $direct -Target $stage)
    try { Assert-Launch $direct 38 'stage junction' }
    finally { [IO.Directory]::Delete($direct) }

    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
using System.Text;
public static class FixturePaths {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern uint GetShortPathName(string path, StringBuilder result, uint capacity);
}
'@
    $short = [Text.StringBuilder]::new(1024)
    $length = [FixturePaths]::GetShortPathName($stage, $short, 1024)
    if (!$length -or $length -ge 1024) { throw 'Short path query failed' }
    if ($short.ToString() -ine $stage) {
        Assert-Launch $short.ToString() 0 '8.3 path'
    } else { Write-Host 'SKIP no 8.3 alias on this volume' }

    $stream = [IO.File]::OpenWrite("$stage\Silent.vst3")
    try { $stream.WriteByte(0) } finally { $stream.Dispose() }
    Assert-Failure list 14
} finally {
    Pop-Location
    # Only the generated flat staging directory. Never recurse through links.
    foreach ($file in [IO.Directory]::GetFiles($stage)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($stage)
    [IO.Directory]::Delete($parent)
    [IO.Directory]::Delete($root)
}
exit 0
