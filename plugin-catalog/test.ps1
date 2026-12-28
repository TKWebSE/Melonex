#requires -Version 7.0
param([string]$SdkRoot)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
Set-StrictMode -Version Latest
if ($SdkRoot) {
    $env:DOTNET_ROOT = (Resolve-Path -LiteralPath $SdkRoot).Path
    $dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
} else {
    $dotnet = 'dotnet.exe'
}
& $dotnet build "$PSScriptRoot\Catalog.csproj" -c Release --source $PSScriptRoot
if ($LASTEXITCODE) { throw 'Catalog build failed' }
$cli = "$PSScriptRoot\bin\Release\net10.0-windows\Catalog.exe"
$dir = [IO.Directory]::CreateTempSubdirectory('dtm-catalog-').FullName
$file = Join-Path $dir 'Empty File.vst3'
$bundle = Join-Path $dir 'Empty Bundle.vst3'

function Assert-Rejected([string[]]$Arguments) {
    $output = & $cli @Arguments 2>$null
    if ($LASTEXITCODE -ne 2 -or $null -ne $output) { throw "Expected rejection: $Arguments" }
}

try {
    [IO.File]::Create($file).Dispose()
    [void][IO.Directory]::CreateDirectory($bundle)
    foreach ($choice in 0,1,2) {
        $options = @()
        if ($choice) { $options = @('--select',"$choice") }
        $json = & $cli @options $file $bundle
        if ($LASTEXITCODE) { throw "Failed selection $choice" }
        $data = $json | ConvertFrom-Json
        if (($data.PSObject.Properties.Name -join ',') -cne 'status,enabled,candidates' -or
            $data.status -cne 'unverified' -or $data.enabled -isnot [bool] -or $data.enabled -or
            $data.candidates.Count -ne 2) { throw 'Unexpected catalog response' }
        foreach ($i in 1,2) {
            $item = $data.candidates[$i-1]
            if (($item.PSObject.Properties.Name -join ',') -cne 'number,selected,path,isDirectory' -or
                $item.number -ne $i -or $item.path -cne @($file,$bundle)[$i-1] -or
                $item.isDirectory -isnot [bool] -or $item.isDirectory -ne ($i -eq 2) -or
                $item.selected -isnot [bool] -or $item.selected -ne ($i -eq $choice)) {
                throw "Unexpected candidate $i for selection $choice"
            }
        }
    }
    foreach ($bad in @($file, $file.ToUpperInvariant(), 'relative.vst3', "$dir\missing.vst3",
                       "$dir\Empty Bundle.vst3\..\Empty File.vst3", "$dir\bad.txt",
                       "$dir\Empty File.vst3:stream.vst3", "$dir\NUL.vst3")) {
        Assert-Rejected @($file,$bad)
    }
    foreach ($bad in '0','3','abc') { Assert-Rejected @('--select',$bad,$file,$bundle) }
    Write-Host 'PASS plugin catalog CLI: list, two selections, 11 rejections'
} finally {
    [IO.File]::Delete($file)
    if ([IO.Directory]::Exists($bundle)) { [IO.Directory]::Delete($bundle) }
    [IO.Directory]::Delete($dir)
}
exit 0
