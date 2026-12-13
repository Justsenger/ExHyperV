$ErrorActionPreference = "Stop"
$repoRoot = (& git rev-parse --show-toplevel | Select-Object -First 1).Trim()
& git -C $repoRoot config core.hooksPath .githooks
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Configured git core.hooksPath = .githooks for $repoRoot" -ForegroundColor Green
Write-Host "Every git push will now run local contract, sync, and build checks automatically." -ForegroundColor Cyan
