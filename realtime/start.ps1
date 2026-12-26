$env:DOTNET_ROOT = Join-Path (Split-Path $PSScriptRoot) 'out\sdk'
& "$PSScriptRoot\bin\Release\net10.0-windows\DTM15.exe"
