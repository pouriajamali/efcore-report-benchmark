param(
    [string]$Dotnet = 'dotnet',
    [string]$LocalDb = 'SqlLocalDB.exe',
    [string]$Packages = (Join-Path $PSScriptRoot '.work/p'),
    [string]$Feed
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_PROCESSOR_COUNT = '2'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot '.work/home'
$project = Join-Path $PSScriptRoot 'Skew/Skew.csproj'
$restoreOptions = @()
if ($Feed) {
    if (-not (Test-Path -LiteralPath $Feed -PathType Container)) { throw 'Expected a local package directory.' }
    $restoreOptions = @('--source', (Resolve-Path -LiteralPath $Feed).Path, '-p:NuGetAudit=false')
}
& $Dotnet restore $project --locked-mode --packages $Packages @restoreOptions
if ($LASTEXITCODE) { throw 'Locked restore failed.' }
& $Dotnet build $project -c Release --no-restore -m:2 -p:UseSharedCompilation=false
if ($LASTEXITCODE) { throw 'Release build failed.' }

$id = [guid]::NewGuid().ToString('N')
$instance = "ReportSkew_$id"
$run = Join-Path $PSScriptRoot ".work/$id"
New-Item -ItemType Directory -Path $run | Out-Null
& $LocalDb create $instance 15.0
if ($LASTEXITCODE) { throw 'SQL Server 2019 LocalDB creation failed.' }
try {
    & $LocalDb start $instance
    if ($LASTEXITCODE) { throw 'LocalDB start failed.' }
    & $Dotnet (Join-Path $PSScriptRoot 'Skew/bin/Release/net10.0/Skew.dll') $run
    if ($LASTEXITCODE) { throw 'Measurement or correctness check failed.' }
} finally {
    & $LocalDb stop $instance
    if ($LASTEXITCODE) { throw 'Could not stop the dedicated LocalDB instance.' }
    & $LocalDb delete $instance
    if ($LASTEXITCODE) { throw 'Could not remove the dedicated LocalDB registration.' }
}
Write-Host "Run directory: $run"
Write-Host "Verify with python -B scripts/verify_skew.py `"$run`""
