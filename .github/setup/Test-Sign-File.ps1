$ErrorActionPreference = 'Stop'

# Exercise the signing script without touching certificates or signing a real file.
$expected = 'A' * 40
$other = 'B' * 40
$state = @{ Signatures = 0; Signs = 0; Verifies = 0; Before = $other; After = $expected; AfterStatus = 'Valid' }
$signScript = Join-Path $PSScriptRoot 'Sign-File.ps1'

function Get-AuthenticodeSignature([string]$LiteralPath) {
    $state.Signatures++
    $signer = if ($state.Signs -eq 0) { $state.Before } else { $state.After }
    $status = if ($state.Signs -eq 0) { 'Valid' } else { $state.AfterStatus }
    return [pscustomobject]@{ Status = $status; SignerCertificate = @{ Thumbprint = $signer } }
}

function Get-ChildItem($Path, $ErrorAction) {
    return [pscustomobject]@{ HasPrivateKey = $true; Thumbprint = $expected }
}

function Test-Path([string]$LiteralPath) { return $false }
function Get-Command($Name, $ErrorAction) { return @{ Source = 'Invoke-TestSignTool' } }
function Start-Sleep([int]$Seconds) {}

function Invoke-TestSignTool {
    switch ($args[0]) {
        'sign' {
            if ($args[1] -ne '/sha1' -or $args[2] -cne $expected) { throw 'Unexpected signing thumbprint' }
            $state.Signs++
        }
        'verify' { $state.Verifies++ }
        default { throw "Unexpected SignTool action: $($args[0])" }
    }
    $global:LASTEXITCODE = 0
}

function Assert-Rejected([string]$Thumbprint, [string]$Message) {
    try { & $signScript -FilePath $PSCommandPath -CertificateSHA1 $Thumbprint }
    catch {
        if ($_.Exception.Message -like "$Message*") { return }
        throw
    }
    throw 'Expected signing to fail'
}

Assert-Rejected ('-' + $expected) 'CERTUM_CERTIFICATE_SHA1 is missing or invalid'
if ($state.Signatures -ne 0 -or $state.Signs -ne 0) {
    throw 'An invalid configured thumbprint reached signature inspection or signing'
}

& $signScript -FilePath $PSCommandPath -CertificateSHA1 $expected.ToLowerInvariant()
if ($LASTEXITCODE -ne 0 -or $state.Signatures -ne 2 -or $state.Signs -ne 1 -or $state.Verifies -ne 1) {
    throw 'A valid signature from a different certificate must be replaced and verified'
}

$state.Signatures = $state.Signs = $state.Verifies = 0
$state.Before = $expected.ToLowerInvariant()
& $signScript -FilePath $PSCommandPath -CertificateSHA1 $expected
if ($LASTEXITCODE -ne 0 -or $state.Signatures -ne 1 -or $state.Signs -ne 0) {
    throw 'A valid signature from the configured certificate should be kept'
}

foreach ($result in @(
    @{ Thumbprint = $other; Status = 'Valid' },
    @{ Thumbprint = $expected; Status = 'NotTrusted' }
)) {
    $state.Signatures = $state.Signs = $state.Verifies = 0
    $state.Before = $other
    $state.After = $result.Thumbprint
    $state.AfterStatus = $result.Status
    Assert-Rejected $expected 'Signing failed after 10 attempts'
    if ($state.Signatures -ne 11 -or $state.Signs -ne 10 -or $state.Verifies -ne 10) {
        throw 'Signing must retry when Authenticode does not confirm the expected valid signer'
    }
}

Write-Host 'Signing certificate regression checks passed'
