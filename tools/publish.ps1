param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\Miaosoft.AutoUI-win-x64')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    throw "Output already exists. Choose a new empty path; existing user files will not be overwritten: $output"
}
& dotnet test (Join-Path $root 'tests\Miaosoft.AutoUI.Tests\Miaosoft.AutoUI.Tests.csproj') -c Release --blame-hang-timeout 60s -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Tests failed; publishing cancelled.' }
& dotnet publish (Join-Path $root 'src\Miaosoft.AutoUI.Runner\Miaosoft.AutoUI.Runner.csproj') -c Release -r win-x64 --self-contained true -o $output
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item -LiteralPath (Join-Path $root 'config.example.json') -Destination (Join-Path $output 'config.json')
Copy-Item -LiteralPath (Join-Path $root 'config.example.json') -Destination $output
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $output
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $output
$docs = New-Item -ItemType Directory -Path (Join-Path $output 'docs')
Copy-Item -LiteralPath (Join-Path $root 'docs\api.md') -Destination $docs.FullName
Copy-Item -LiteralPath (Join-Path $root 'docs\migration.md') -Destination $docs.FullName
if (Get-ChildItem -LiteralPath $output -Recurse -Force | Where-Object FullName -Match '[\\/](private|examples|Miaosoft\.AutoUI\.Catalog)[\\/]') {
    throw 'Publish output unexpectedly contains private content.'
}
Write-Host "Package: $output"
Write-Host 'Miaosoft.AutoUI.Runner.exe is infrastructure-only. Use --help for read-only probe commands.'
