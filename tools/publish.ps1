param(
    [string]$OutputDirectory = (Join-Path $PSScriptRoot '..\artifacts\UiAutomation-win-x64')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) {
    throw "Output already exists. Choose a new empty path; existing user files will not be overwritten: $output"
}
& dotnet test (Join-Path $root 'tests\UiAutomation.Tests\UiAutomation.Tests.csproj') -c Release --blame-hang-timeout 60s -v minimal
if ($LASTEXITCODE -ne 0) { throw 'Tests failed; publishing cancelled.' }
& dotnet publish (Join-Path $root 'src\UiAutomation.Runner\UiAutomation.Runner.csproj') -c Release -r win-x64 --self-contained true -o $output
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
Copy-Item -LiteralPath (Join-Path $root 'config.example.json') -Destination (Join-Path $output 'config.json')
Copy-Item -LiteralPath (Join-Path $root 'config.example.json') -Destination $output
Copy-Item -LiteralPath (Join-Path $root 'README.md') -Destination $output
$docs = New-Item -ItemType Directory -Path (Join-Path $output 'docs')
Copy-Item -LiteralPath (Join-Path $root 'docs\api.md') -Destination $docs.FullName
Copy-Item -LiteralPath (Join-Path $root 'docs\migration.md') -Destination $docs.FullName
Write-Host "Package: $output"
Write-Host 'UiAutomation.Runner.exe starts an empty UserFlow. Use --help for probe and example commands.'
Write-Host 'Historical application selectors require real-platform calibration before business use.'
