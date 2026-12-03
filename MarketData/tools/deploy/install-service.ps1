param(
    [Parameter(Mandatory = $false)]
    [string]$ServiceName = "MarketDataWorker",

    [Parameter(Mandatory = $false)]
    [string]$Executable = (Join-Path $PSScriptRoot "MarketData.Worker.exe"),

    [Parameter(Mandatory = $false)]
    [string]$DisplayName = "Market Data Worker"
)

$ErrorActionPreference = "Stop"
if (-not (Test-Path $Executable)) {
    throw "Worker executable not found: $Executable"
}

$binary = "`"$(Resolve-Path $Executable)`""
$existing = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction SilentlyContinue
if ($null -ne $existing) {
    throw "Service '$ServiceName' already exists. Uninstall it before reinstalling."
}

& sc.exe create $ServiceName binPath= $binary start= auto DisplayName= $DisplayName
if ($LASTEXITCODE -ne 0) {
    throw "Service creation failed with exit code $LASTEXITCODE."
}

& sc.exe config $ServiceName start= delayed-auto
& sc.exe description $ServiceName "Collects neutral market data and writes DuckDB and Parquet archives."
Write-Host "Installed $ServiceName. Configure CTP environment variables before starting."
