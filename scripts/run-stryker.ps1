# Copyright (c) Erickson Lopez. MIT License.
<#
.SYNOPSIS
    Runs Stryker.NET mutation testing locally across all or selected ecosystem packages.
.DESCRIPTION
    Executes Stryker with package-specific configuration files and designated output directories.
.PARAMETER Package
    Target package to mutate (default: "All"). Accepts any package key or "All".
.PARAMETER MutationLevel
    Mutation level to run (Basic, Standard, Advanced). Default is Standard.
#>

[CmdletBinding()]
param (
    [string]$Package = "All",
    [ValidateSet("Basic", "Standard", "Advanced")]
    [string]$MutationLevel = "Standard"
)

$ErrorActionPreference = "Stop"

$packages = [ordered]@{
    "Core"                = @{ config = "stryker-core-config.json"; output = "StrykerOutput/core"; testDir = "tests/EricksonLopez.Transaction.Tests" }
    "Abstractions"        = @{ config = "stryker-abstractions-config.json"; output = "StrykerOutput/abstractions"; testDir = "tests/EricksonLopez.Transaction.Abstractions.Tests" }
    "Analyzers"           = @{ config = "stryker-analyzers-config.json"; output = "StrykerOutput/analyzers"; testDir = "tests/EricksonLopez.Transaction.Analyzers.Tests" }
    "Dapper"              = @{ config = "stryker-dapper-config.json"; output = "StrykerOutput/dapper"; testDir = "tests/EricksonLopez.Transaction.Dapper.Tests" }
    "EntityFrameworkCore" = @{ config = "stryker-efcore-config.json"; output = "StrykerOutput/efcore"; testDir = "tests/EricksonLopez.Transaction.EntityFrameworkCore.Tests" }
    "MariaDb"             = @{ config = "stryker-mariadb-config.json"; output = "StrykerOutput/mariadb"; testDir = "tests/EricksonLopez.Transaction.MariaDb.Tests" }
    "Mediator"            = @{ config = "stryker-mediator-config.json"; output = "StrykerOutput/mediator"; testDir = "tests/EricksonLopez.Transaction.Mediator.Tests" }
    "MySql"               = @{ config = "stryker-mysql-config.json"; output = "StrykerOutput/mysql"; testDir = "tests/EricksonLopez.Transaction.MySql.Tests" }
    "Oracle"              = @{ config = "stryker-oracle-config.json"; output = "StrykerOutput/oracle"; testDir = "tests/EricksonLopez.Transaction.Oracle.Tests" }
    "PostgreSql"          = @{ config = "stryker-postgresql-config.json"; output = "StrykerOutput/postgresql"; testDir = "tests/EricksonLopez.Transaction.PostgreSql.Tests" }
    "Resilience"          = @{ config = "stryker-resilience-config.json"; output = "StrykerOutput/resilience"; testDir = "tests/EricksonLopez.Transaction.Resilience.Tests" }
    "Result"              = @{ config = "stryker-result-config.json"; output = "StrykerOutput/result"; testDir = "tests/EricksonLopez.Transaction.Result.Tests" }
    "Sqlite"              = @{ config = "stryker-sqlite-config.json"; output = "StrykerOutput/sqlite"; testDir = "tests/EricksonLopez.Transaction.Sqlite.Tests" }
    "SqlServer"           = @{ config = "stryker-sqlserver-config.json"; output = "StrykerOutput/sqlserver"; testDir = "tests/EricksonLopez.Transaction.SqlServer.Tests" }
    "Testing"             = @{ config = "stryker-testing-config.json"; output = "StrykerOutput/testing"; testDir = "tests/EricksonLopez.Transaction.Testing.Tests" }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Set-Location $repoRoot

$targets = @()
if ($Package -eq "All") {
    $targets = $packages.Keys
} elseif ($packages.Contains($Package)) {
    $targets = @($Package)
} else {
    Write-Error "Unknown package '$Package'. Available options: $($packages.Keys -join ', '), All"
    exit 1
}

Write-Host "==================================================" -ForegroundColor Cyan
Write-Host "  STRYKER.NET LOCAL MUTATION TESTING RUNNER       " -ForegroundColor Cyan
Write-Host "==================================================" -ForegroundColor Cyan
Write-Host "Target Packages: $($targets -join ', ')"
Write-Host "Mutation Level : $MutationLevel`n"

$prevEap = $ErrorActionPreference
$ErrorActionPreference = "Continue"
dotnet tool restore 2>&1 | Out-Null
$useLocalTool = ($LASTEXITCODE -eq 0)
$ErrorActionPreference = $prevEap

$prevStrykerRun = $env:STRYKER_MUTATION_RUN
$env:STRYKER_MUTATION_RUN = "true"
$failed = $false

try {
    foreach ($t in $targets) {
        $entry = $packages[$t]
        $configPath = Join-Path $repoRoot $entry.config
        $outputDir = Join-Path $repoRoot $entry.output
        $testDir = Join-Path $repoRoot $entry.testDir

        if (-not (Test-Path $configPath)) {
            Write-Warning "Configuration file '$($entry.config)' not found. Skipping $t."
            continue
        }

        Write-Host "Running Stryker for $t ($($entry.config))..." -ForegroundColor Yellow
        Push-Location $testDir
        try {
            if ($useLocalTool) {
                dotnet tool run dotnet-stryker --config-file $configPath --mutation-level $MutationLevel --concurrency 2 --output $outputDir
            } else {
                dotnet stryker --config-file $configPath --mutation-level $MutationLevel --concurrency 2 --output $outputDir
            }
            $strykerExit = $LASTEXITCODE
        } finally {
            Pop-Location
        }
        if ($strykerExit -ne 0) {
            Write-Host "[FAIL] Stryker failed or fell below break threshold for $t" -ForegroundColor Red
            $failed = $true
        } else {
            Write-Host "[OK] $t passed Stryker mutation testing." -ForegroundColor Green
        }
    }
} finally {
    if ($null -eq $prevStrykerRun) {
        Remove-Item Env:STRYKER_MUTATION_RUN -ErrorAction SilentlyContinue
    } else {
        $env:STRYKER_MUTATION_RUN = $prevStrykerRun
    }
}

if ($failed) {
    Write-Host "`nOne or more packages failed the mutation quality gate." -ForegroundColor Red
    exit 1
}

Write-Host "`nAll tested packages passed the Stryker mutation quality gate!" -ForegroundColor Green
exit 0
