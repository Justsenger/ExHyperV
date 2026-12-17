[CmdletBinding()]
param(
    [string]$RemoteName = "",
    [string]$RemoteUrl = "",
    [switch]$All,
    [string]$Range = ""
)

$ErrorActionPreference = "Stop"
try {
    [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
} catch {}

$zeroSha = "0000000000000000000000000000000000000000"
$repoRoot = (& git rev-parse --show-toplevel 2>$null | Select-Object -First 1)
if ([string]::IsNullOrWhiteSpace($repoRoot)) {
    throw "[pre-push] Unable to resolve git repository root."
}
$repoRoot = [System.IO.Path]::GetFullPath($repoRoot.Trim())

function Invoke-Step {
    param(
        [string]$Title,
        [scriptblock]$Action,
        [string]$FixHint = ""
    )
    Write-Host "[pre-push] $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        Write-Host ""
        Write-Host "[pre-push] BLOCKED: $Title failed (exit code $LASTEXITCODE)." -ForegroundColor Red
        if (-not [string]::IsNullOrWhiteSpace($FixHint)) {
            Write-Host "[pre-push] Fix: $FixHint" -ForegroundColor Yellow
        }
        exit 1
    }
}

$changedFiles = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

if (-not $All) {
    if (-not [string]::IsNullOrWhiteSpace($Range)) {
        $diffOut = & git -C $repoRoot diff --name-only $Range 2>$null
        if ($LASTEXITCODE -eq 0) {
            foreach ($line in $diffOut) {
                if (-not [string]::IsNullOrWhiteSpace($line)) { [void]$changedFiles.Add($line.Trim().Replace('\', '/')) }
            }
        }
    } elseif ([Console]::IsInputRedirected) {
        $lines = @()
        while ($null -ne ($line = [Console]::In.ReadLine())) {
            if (-not [string]::IsNullOrWhiteSpace($line)) { $lines += $line.Trim() }
        }
        $hasPush = $false
        foreach ($entry in $lines) {
            $parts = $entry -split '\s+'
            if ($parts.Length -lt 4) { continue }
            $localSha = $parts[1]
            $remoteSha = $parts[3]
            if ($localSha -eq $zeroSha) { continue }
            $hasPush = $true
            if ($remoteSha -eq $zeroSha) {
                $base = (& git -C $repoRoot merge-base $localSha origin/main 2>$null | Select-Object -First 1)
                if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($base)) {
                    $rangeArg = "$($base.Trim())..$localSha"
                    $files = & git -C $repoRoot diff --name-only $rangeArg 2>$null
                } else {
                    $files = & git -C $repoRoot diff-tree --no-commit-id --name-only -r --root $localSha 2>$null
                }
            } else {
                $files = & git -C $repoRoot diff --name-only "$remoteSha..$localSha" 2>$null
            }
            if ($LASTEXITCODE -eq 0) {
                foreach ($f in $files) {
                    if (-not [string]::IsNullOrWhiteSpace($f)) { [void]$changedFiles.Add($f.Trim().Replace('\', '/')) }
                }
            }
        }
        if (-not $hasPush) {
            Write-Host "[pre-push] Branch/tag deletion only, skipping build checks." -ForegroundColor DarkGray
            exit 0
        }
    } else {
        $All = $true
    }
}

function Test-AnyPath {
    param([string[]]$Prefixes)
    if ($All) { return $true }
    foreach ($file in $changedFiles) {
        foreach ($prefix in $Prefixes) {
            if ($file.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
                return $true
            }
        }
    }
    return $false
}

$checkCore = Test-AnyPath @(
    "src/ExHyperV.Core/", "src/ExHyperV.Core.Tests/", "src/ExHyperV.App/",
    "src/ExHyperV.Server/", "src/ExHyperV.Mcp/", "src/ExHyperV.WoW/",
    "website/src/api/", "global.json", "Directory.Build", "Directory.Packages.props",
    ".github/workflows/core-tests.yml", ".githooks/"
)
$checkWow = Test-AnyPath @(
    "src/ExHyperV.WoW/", "website/", "src/ExHyperV.Core/",
    "src/ExHyperV.App/Assets/Styles.xaml", "src/ExHyperV.App/Localization/", "src/ExHyperV.App/UI/",
    "src/ExHyperV.Server/", "src/ExHyperV.Mcp/Localization/",
    ".github/workflows/website.yml", "global.json", "Directory.Build", "Directory.Packages.props"
)
$checkServer = Test-AnyPath @(
    "src/ExHyperV.Server/", "src/ExHyperV.Server.Tests/", "src/ExHyperV.Core/",
    "src/ExHyperV.WoW/scripts/i18n", "src/ExHyperV.WoW/scripts/console-wire.js",
    ".github/workflows/server-tests.yml", "global.json", "Directory.Build", "Directory.Packages.props"
)
$checkMcp = Test-AnyPath @(
    "src/ExHyperV.Mcp/", "src/ExHyperV.Mcp.Tests/", "src/ExHyperV.Core/",
    ".github/workflows/mcp-tests.yml", "global.json", "Directory.Build", "Directory.Packages.props"
)
$checkApp = Test-AnyPath @("src/ExHyperV.App/", "src/ExHyperV.Core/", "global.json", "Directory.Build", "Directory.Packages.props")

if (-not ($checkCore -or $checkWow -or $checkServer -or $checkMcp -or $checkApp)) {
    Write-Host "[pre-push] No build or contract paths modified, push allowed." -ForegroundColor Green
    exit 0
}

# Block pushing while gated source directories have uncommitted changes that would skew local checks.
$dirtyLines = & git -C $repoRoot status --porcelain
if ($dirtyLines) {
    $dirtyGated = @()
    foreach ($dl in $dirtyLines) {
        if ($dl.Length -lt 4) { continue }
        $rel = $dl.Substring(3).Trim().Trim('"').Replace('\', '/')
        if (($checkCore -and ($rel.StartsWith("src/ExHyperV.Core/") -or $rel.StartsWith("src/ExHyperV.Core.Tests/") -or $rel.StartsWith("website/src/api/"))) -or
            ($checkWow -and ($rel.StartsWith("src/ExHyperV.WoW/") -or $rel.StartsWith("website/") -or $rel.StartsWith("src/ExHyperV.App/Localization/") -or $rel.StartsWith("src/ExHyperV.App/UI/"))) -or
            ($checkServer -and ($rel.StartsWith("src/ExHyperV.Server/") -or $rel.StartsWith("src/ExHyperV.Server.Tests/"))) -or
            ($checkMcp -and ($rel.StartsWith("src/ExHyperV.Mcp/") -or $rel.StartsWith("src/ExHyperV.Mcp.Tests/"))) -or
            ($checkApp -and $rel.StartsWith("src/ExHyperV.App/"))) {
            $dirtyGated += $rel
        }
    }
    if ($dirtyGated.Count -gt 0) {
        Write-Host "[pre-push] BLOCKED: Uncommitted changes detected in gated paths:" -ForegroundColor Red
        $dirtyGated | Select-Object -First 10 | ForEach-Object { Write-Host "  - $_" -ForegroundColor Yellow }
        Write-Host "[pre-push] Commit or stash these changes before pushing so local verification matches the pushed commit." -ForegroundColor Yellow
        exit 1
    }
}

Push-Location $repoRoot
try {
    if ($checkCore) {
        Invoke-Step -Title "Core contracts & API.md fingerprint (--check)" -Action {
            & dotnet run --project src/ExHyperV.Core/Contracts/Generator --configuration Release -p:RestoreLockedMode=true -- --check
        } -FixHint "dotnet run --project src/ExHyperV.Core/Contracts/Generator --configuration Release -p:RestoreLockedMode=true -- --write"

        Invoke-Step -Title "Core public API test catalog audit (--audit-tests)" -Action {
            & dotnet run --project src/ExHyperV.Core.Tests/Tools/Catalog -p:RestoreLockedMode=true -- --audit-tests .
        } -FixHint "Update src/ExHyperV.Core.Tests/TestPlanning/TestCatalog.json for any new public Core API."

        Invoke-Step -Title "Build ExHyperV.Core (Release)" -Action {
            & dotnet build src/ExHyperV.Core/ExHyperV.Core.csproj -c Release -v minimal
        }

        Invoke-Step -Title "Core fast architecture, planning & contract gate tests" -Action {
            & dotnet test src/ExHyperV.Core.Tests/ExHyperV.Core.Tests.csproj --results-directory .cache/test-results/ExHyperV.Core.Tests --filter "FullyQualifiedName~ArchitectureTests|FullyQualifiedName~ArchitectureContractGateTests|FullyQualifiedName~TestPlanningTests" -c Release -p:RestoreLockedMode=true -v minimal
        } -FixHint "Fix line-count budgets, [TestCategory] attributes, TestCatalog executors, or contract mismatches."

        Invoke-Step -Title "Core full CI suite (Regression + WindowsIntegration, Release)" -Action {
            $prevWin = $env:EXHYPERV_TEST_WINDOWS
            $env:EXHYPERV_TEST_WINDOWS = "1"
            try {
                & dotnet test src/ExHyperV.Core.Tests/ExHyperV.Core.Tests.csproj --no-build --results-directory .cache/test-results/ExHyperV.Core.Tests --filter "(TestCategory=Regression|TestCategory=WindowsIntegration)" -c Release -v minimal
            } finally {
                if ($null -eq $prevWin) { Remove-Item Env:EXHYPERV_TEST_WINDOWS -ErrorAction SilentlyContinue } else { $env:EXHYPERV_TEST_WINDOWS = $prevWin }
            }
        } -FixHint "Run full Core CI suite locally and fix all failing tests before pushing."
    }

    if ($checkWow) {
        Invoke-Step -Title "WoW / Website data sync (--check)" -Action {
            & node website/scripts/sync-exhyperv-wow.mjs --check
        } -FixHint "node website/scripts/sync-wow-data.mjs --write"

        Invoke-Step -Title "WoW unit tests (npm test)" -Action {
            & npm --prefix src/ExHyperV.WoW test
        }

        if (Test-Path (Join-Path $repoRoot "src\ExHyperV.WoW\node_modules\.bin\tsc.cmd")) {
            Invoke-Step -Title "WoW TypeScript check (npm run typecheck)" -Action {
                & npm --prefix src/ExHyperV.WoW run typecheck
            }
        }

        if (Test-Path (Join-Path $repoRoot "website\node_modules")) {
            $pnpmCmd = Get-Command pnpm -ErrorAction SilentlyContinue
            if ($pnpmCmd) {
                Invoke-Step -Title "Website full CI build & verify (pnpm build && pnpm verify)" -Action {
                    Push-Location (Join-Path $repoRoot "website")
                    try {
                        & pnpm build
                        if ($LASTEXITCODE -ne 0) { return }
                        & pnpm verify
                    } finally {
                        Pop-Location
                    }
                } -FixHint "Fix website build or failing tests in website/scripts/ before pushing."
            } else {
                Invoke-Step -Title "Website script tests (test-win11-apps & test-wow-security)" -Action {
                    Push-Location (Join-Path $repoRoot "website")
                    try {
                        & node --test scripts/test-win11-apps.mjs scripts/test-wow-security.mjs
                    } finally {
                        Pop-Location
                    }
                }
            }
        }
    }

    if ($checkServer) {
        Invoke-Step -Title "Server build & full test suite" -Action {
            & dotnet test src/ExHyperV.Server.Tests/ExHyperV.Server.Tests.csproj --results-directory .cache/test-results/ExHyperV.Server.Tests -v minimal
        } -FixHint "If Core public contract intentionally changed, review and update src/ExHyperV.Server/Api/Contracts.sha256."
    }

    if ($checkMcp) {
        Invoke-Step -Title "MCP build & full test suite" -Action {
            & dotnet test src/ExHyperV.Mcp.Tests/ExHyperV.Mcp.Tests.csproj --results-directory .cache/test-results/ExHyperV.Mcp.Tests -v minimal
        } -FixHint "If Core public contract intentionally changed, review and update src/ExHyperV.Mcp/Api/Contracts.sha256."
    }

    if ($checkApp) {
        $arch = $env:PROCESSOR_ARCHITEW6432
        if ([string]::IsNullOrWhiteSpace($arch)) { $arch = $env:PROCESSOR_ARCHITECTURE }
        $platform = if ($arch -eq "ARM64") { "ARM64" } else { "x64" }
        Invoke-Step -Title "Build ExHyperV.App ($platform Debug)" -Action {
            & dotnet build src/ExHyperV.App/ExHyperV.App.csproj "-p:Platform=$platform" -c Debug -v minimal
        }
    }

    Write-Host "[pre-push] ALL LOCAL CI GATES PASSED. Proceeding with push." -ForegroundColor Green
    exit 0
}
finally {
    Pop-Location
}
