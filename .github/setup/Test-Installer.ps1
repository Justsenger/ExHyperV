[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$InstallerPath,

    [string]$ExpectedVersion,

    [string]$PortablePath,

    [string]$ExpectedApplicationHash,

    [switch]$VerifyLaunch,

    [switch]$RequireValidSignatures,

    [string]$ExpectedCertificateThumbprint
)

$ErrorActionPreference = "Stop"
if ($ExpectedCertificateThumbprint -and $ExpectedCertificateThumbprint -notmatch '\A[0-9a-fA-F]{40}\z') {
    throw "ExpectedCertificateThumbprint must be a 40-character hexadecimal thumbprint"
}
$checkSignatures = $RequireValidSignatures -or $ExpectedCertificateThumbprint
$installer = (Resolve-Path -LiteralPath $InstallerPath).Path
$installDirectory = Join-Path $env:ProgramFiles "ExHyperV"
$installedExe = Join-Path $installDirectory "ExHyperV.exe"
$startMenuShortcut = Join-Path ([Environment]::GetFolderPath("CommonPrograms")) "ExHyperV\ExHyperV.lnk"
$desktopShortcut = Join-Path ([Environment]::GetFolderPath("CommonDesktopDirectory")) "ExHyperV.lnk"
$uninstaller = Join-Path $installDirectory "unins000.exe"

function Get-UninstallEntries {
    $entries = Get-ItemProperty "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*" -ErrorAction SilentlyContinue |
        Where-Object { $_.DisplayName -eq "ExHyperV" }
    return ,@($entries)
}

function Invoke-Process([string]$filePath, [string]$arguments) {
    $process = Start-Process -FilePath $filePath -ArgumentList $arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) {
        throw "Process failed with exit code $($process.ExitCode): $filePath"
    }
}

function Assert-Exists([string]$path, [string]$description) {
    if (-not (Test-Path -LiteralPath $path)) { throw "$description was not created: $path" }
}

function Assert-ShortcutTarget([string]$path) {
    Assert-Exists $path "Shortcut"
    $shell = New-Object -ComObject WScript.Shell
    $target = $shell.CreateShortcut($path).TargetPath
    if (-not [string]::Equals($target, $installedExe, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Unexpected shortcut target: $target"
    }
}

function Assert-ValidSignature([string]$path, [string]$description) {
    Assert-Exists $path $description
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($signature.Status -ne "Valid") {
        throw "$description does not have a valid Authenticode signature: $($signature.Status)"
    }
    if ($ExpectedCertificateThumbprint -and $signature.SignerCertificate.Thumbprint -ne $ExpectedCertificateThumbprint) {
        throw "$description was signed with an unexpected certificate"
    }
}

function Assert-ApplicationWindow([string]$path, [switch]$Portable) {
    $process = Start-Process -FilePath $path -WorkingDirectory (Split-Path -Parent $path) -PassThru
    $window = $process
    try {
        $deadline = (Get-Date).AddSeconds(60)
        do {
            Start-Sleep -Milliseconds 300
            $process.Refresh()
            if ($process.HasExited) { throw "Application exited with code $($process.ExitCode): $path" }
            if ($Portable -and $window.Id -eq $process.Id) {
                $child = Get-CimInstance Win32_Process -Filter "ParentProcessId = $($process.Id) AND Name = 'ExHyperV.exe'" | Select-Object -First 1
                if ($child) { $window = Get-Process -Id $child.ProcessId -ErrorAction Stop }
            }
            $window.Refresh()
            if ($window.MainWindowHandle -ne 0) { break }
        } while ((Get-Date) -lt $deadline)
        Start-Sleep -Seconds 5
        $window.Refresh()
        # A custom WinUI title bar can expose an empty Win32 caption.
        if ($window.HasExited -or $window.MainWindowHandle -eq 0 -or !$window.Responding -or
            ($window.MainWindowTitle -and $window.MainWindowTitle -ne 'ExHyperV')) {
            throw "ExHyperV did not display a responsive main window: $path"
        }
        foreach ($running in @($process, $window)) {
            $modules = @($running.Modules | ForEach-Object ModuleName)
            if ($modules -match '^(hostfxr|hostpolicy|coreclr|clrjit|clr)\.dll$') {
                throw "Shared .NET components loaded by $($running.Id): $modules"
            }
        }
    }
    finally {
        if ($window.Id -ne $process.Id) {
            if (!$window.HasExited) {
                $null = $window.CloseMainWindow()
                if (!$window.WaitForExit(10000)) { $window.Kill() }
            }
            $window.Dispose()
            $null = $process.WaitForExit(10000)
        }
        if (!$process.HasExited) {
            $null = $process.CloseMainWindow()
            if (!$process.WaitForExit(10000)) { $process.Kill() }
        }
        $process.Dispose()
    }
}

if ((Test-Path -LiteralPath $installDirectory) -or (Get-UninstallEntries).Count -gt 0 -or
    (Test-Path -LiteralPath $startMenuShortcut) -or (Test-Path -LiteralPath $desktopShortcut)) {
    throw "Run this test in a clean Windows account. An existing ExHyperV installation or shortcut was found."
}
if ($checkSignatures) {
    Assert-ValidSignature $installer "Installer"
}
if ($PortablePath) {
    $portable = (Resolve-Path -LiteralPath $PortablePath).Path
    if ($checkSignatures) { Assert-ValidSignature $portable "Portable application" }
    if ($VerifyLaunch) { Assert-ApplicationWindow $portable -Portable }
}

try {
    Invoke-Process $installer '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LANG=chinesesimplified /MERGETASKS=!desktopicon'
    Assert-Exists $installedExe "Installed application"
    $installedNativeDir = Join-Path $installDirectory "native\freerdp"
    $installedNativeManifest = Join-Path $installedNativeDir "sha256.json"
    Assert-Exists (Join-Path $installedNativeDir "ExHyperV.FreeRdp.dll") "Installed console native bridge"
    Assert-Exists $installedNativeManifest "Installed console native manifest"
    $manifestHashes = Get-Content -LiteralPath $installedNativeManifest -Raw | ConvertFrom-Json
    $installedNativeDlls = @(Get-ChildItem -LiteralPath $installedNativeDir -File -Filter '*.dll')
    if ($installedNativeDlls.Count -eq 0) {
        throw "No console native DLLs found in $installedNativeDir"
    }
    foreach ($dll in $installedNativeDlls) {
        $expectedHash = $manifestHashes.$($dll.Name)
        if (-not $expectedHash) {
            throw "Unexpected console native DLL missing from manifest: $($dll.Name)"
        }
        $actualHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $dll.FullName).Hash
        if (-not [string]::Equals($actualHash, $expectedHash, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Console native hash mismatch for $($dll.Name)"
        }
        if ($checkSignatures) {
            Assert-ValidSignature $dll.FullName "Installed console native library ($($dll.Name))"
        }
    }
    if ($ExpectedApplicationHash -and (Get-FileHash -LiteralPath $installedExe).Hash -ne $ExpectedApplicationHash) {
        throw "The installed executable differs from the NativeAOT publish output"
    }
    if ($checkSignatures) {
        Assert-ValidSignature $installedExe "Installed application"
        Assert-ValidSignature $uninstaller "Uninstaller"
    }
    if ($VerifyLaunch) { Assert-ApplicationWindow $installedExe }
    Assert-ShortcutTarget $startMenuShortcut
    if (Test-Path -LiteralPath $desktopShortcut) {
        throw "The desktop shortcut was created even though it was disabled"
    }

    $entries = Get-UninstallEntries
    if ($entries.Count -ne 1) { throw "Expected one uninstall entry, found $($entries.Count)" }
    if ($ExpectedVersion -and $entries[0].DisplayVersion -ne $ExpectedVersion) {
        throw "Unexpected installed version: $($entries[0].DisplayVersion)"
    }

    Invoke-Process $installer '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LANG=english /MERGETASKS=desktopicon'
    Assert-ShortcutTarget $startMenuShortcut
    Assert-ShortcutTarget $desktopShortcut
    if ((Get-UninstallEntries).Count -ne 1) {
        throw "The in-place upgrade created duplicate uninstall entries"
    }

    if ($checkSignatures) { Assert-ValidSignature $uninstaller "Uninstaller" }
    else { Assert-Exists $uninstaller "Uninstaller" }
    Invoke-Process $uninstaller '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
    if ((Test-Path -LiteralPath $installDirectory) -or
        (Test-Path -LiteralPath $startMenuShortcut) -or
        (Test-Path -LiteralPath $desktopShortcut) -or
        (Get-UninstallEntries).Count -gt 0) {
        throw "Installer residue remained after uninstall"
    }
}
finally {
    if (Test-Path -LiteralPath $uninstaller) {
        $canRunCleanup = $true
        if ($checkSignatures) {
            try { Assert-ValidSignature $uninstaller "Uninstaller" }
            catch {
                $canRunCleanup = $false
                Write-Warning $_.Exception.Message
            }
        }
        if ($canRunCleanup) {
            Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait | Out-Null
        }
    }
}

Write-Host "Installer test passed"
