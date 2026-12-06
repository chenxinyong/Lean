param(
    [Parameter(Mandatory = $false)]
    [string]$Output = "publish\worker",

    [Parameter(Mandatory = $false)]
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repositoryRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$project = Join-Path $repositoryRoot "MarketData\src\MarketData.Worker\MarketData.Worker.csproj"
$destination = if ([System.IO.Path]::IsPathRooted($Output)) {
    [System.IO.Path]::GetFullPath($Output)
} else {
    [System.IO.Path]::GetFullPath(
        (Join-Path $repositoryRoot $Output))
}

dotnet publish $project `
    --configuration $Configuration `
    --runtime win-x64 `
    --self-contained false `
    --output $destination

Copy-Item (Join-Path $PSScriptRoot "install-service.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "uninstall-service.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "watchdog.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "install-watchdog.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "verify-single-node.ps1") $destination -Force
Copy-Item (Join-Path $PSScriptRoot "README.md") $destination -Force
$securityDestination = Join-Path $destination "tools\security"
New-Item -ItemType Directory -Force -Path $securityDestination | Out-Null
Copy-Item `
    (Join-Path $PSScriptRoot "..\security\new-apikey.ps1") `
    $securityDestination `
    -Force
Write-Host "Worker published to $destination"
