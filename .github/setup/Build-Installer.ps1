[CmdletBinding()]
param(
    [string]$Version,

    [ValidateSet("x64", "arm64")]
    [string[]]$Architecture = @("x64", "arm64"),

    [string]$OutputDirectory = ".cache/release",

    [string]$ApplicationOutputDirectory = ".cache/installer-work",

    [switch]$EnableSigning,

    [switch]$PublishOnly,

    [string]$StageDirectory,

    [string]$PrebuiltPublishRoot,

    [switch]$FastCompression,

    [switch]$EmitSymbols,

    [switch]$IncludeNonAot
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$projectPath = Join-Path $repoRoot "src\ExHyperV.App\ExHyperV.App.csproj"
$installerScript = Join-Path $PSScriptRoot "ExHyperV.iss"
$singleFileSigningScript = Join-Path $PSScriptRoot "Sign-File.ps1"

function Find-MSBuild {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path -LiteralPath $vswhere) {
        $candidate = & $vswhere -latest -products '*' -version '[18.0,19.0)' -requires Microsoft.Component.MSBuild -find "MSBuild\Current\Bin\MSBuild.exe" |
            Select-Object -First 1
        if ($candidate) { return $candidate }
    }
    throw "Visual Studio 2026 MSBuild.exe was not found"
}

function Find-InnoCompiler {
    $command = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 7\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 7\ISCC.exe"),
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe")
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate)) { return $candidate }
    }
    throw "Inno Setup 6 was not found"
}

function Get-ProjectVersion {
    [xml]$project = Get-Content -LiteralPath $projectPath -Raw
    $node = $project.SelectSingleNode("/Project/PropertyGroup/Version")
    if (-not $node -or [string]::IsNullOrWhiteSpace($node.InnerText)) {
        throw "The project version was not found"
    }
    return $node.InnerText.Trim()
}

function Get-NumericVersion([string]$value) {
    $match = [regex]::Match($value, '^(\d+)\.(\d+)(?:\.(\d+))?(?:\.(\d+))?')
    if (-not $match.Success) {
        throw "Version must begin with a numeric version: $value"
    }

    $parts = for ($index = 1; $index -le 4; $index++) {
        if ($match.Groups[$index].Success) { [int]$match.Groups[$index].Value } else { 0 }
    }
    return $parts -join '.'
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-ProjectVersion
}
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.-]*$') {
    throw "Version contains characters that are unsafe in a path or file name: $Version"
}

if ($PublishOnly -and $PrebuiltPublishRoot) {
    throw "PublishOnly and PrebuiltPublishRoot cannot be used together"
}
if ($PublishOnly -and ($Architecture.Count -ne 1 -or [string]::IsNullOrWhiteSpace($StageDirectory))) {
    throw "PublishOnly requires a single Architecture and StageDirectory"
}
if ($IncludeNonAot -and -not $PublishOnly) {
    throw "IncludeNonAot is only supported with PublishOnly"
}

$msbuild = Find-MSBuild
$iscc = if ($PublishOnly) { $null } else { Find-InnoCompiler }
$numericVersion = Get-NumericVersion $Version
$outputPath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($repoRoot, $OutputDirectory))
$applicationRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($repoRoot, $ApplicationOutputDirectory))
New-Item -ItemType Directory -Path $outputPath -Force | Out-Null
New-Item -ItemType Directory -Path $applicationRoot -Force | Out-Null

$definitions = @{
    x64 = @{ Runtime = "win-x64"; Platform = "x64"; InnoArchitecture = "x64compatible" }
    arm64 = @{ Runtime = "win-arm64"; Platform = "ARM64"; InnoArchitecture = "arm64" }
}

$builtFiles = @()
foreach ($item in $Architecture) {
    $definition = $definitions[$item]
    $buildDirectory = Join-Path $applicationRoot $definition.Runtime
    $prebuiltToolPath = $null
    $prebuiltBrotliDir = $null
    $prebuiltNoticesDir = $null

    if ($PrebuiltPublishRoot) {
        $stageRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($repoRoot, $PrebuiltPublishRoot))
        $archStage = Join-Path $stageRoot $definition.Runtime
        $publishDirectory = Join-Path $archStage 'publish'
        if (-not (Test-Path -LiteralPath $publishDirectory)) {
            throw "Prebuilt publish directory was not found: $publishDirectory"
        }
        $prebuiltToolPath = Join-Path $archStage 'tool\WinUI.Publish.dll'
        $prebuiltBrotliDir = Join-Path $archStage 'brotli'
        $prebuiltNoticesDir = Join-Path $archStage 'notices'
        New-Item -ItemType Directory -Path $buildDirectory -Force | Out-Null
    }
    else {
        # Reusing a publish directory can accidentally ship obsolete DLLs from an earlier SDK.
        $publishDirectory = Join-Path $buildDirectory ("publish-" + [Guid]::NewGuid().ToString("N"))
        New-Item -ItemType Directory -Path $publishDirectory -Force | Out-Null

        $debugArgs = if ($EmitSymbols) {
            @("/p:DebugType=portable", "/p:DebugSymbols=true", "/p:StripSymbols=false", "/p:CopyOutputSymbolsToPublishDirectory=true")
        }
        else {
            @("/p:DebugType=none", "/p:DebugSymbols=false")
        }

        & $msbuild $projectPath /restore /t:Publish /nologo /nr:false '/clp:ErrorsOnly;Summary' "/p:Configuration=Release" `
            "/p:UseArtifactsOutput=true" "/p:ArtifactsPath=$buildDirectory" "/p:Platform=$($definition.Platform)" `
            "/p:Version=$Version" "/p:RestoreLockedMode=true" "/p:GenerateSatelliteAssembliesForCore=true" `
            "/p:RuntimeIdentifier=$($definition.Runtime)" "/p:ExHyperVConsoleRuntime=$($definition.Runtime)" `
            "/p:ExHyperVConsolePackageMode=directory" `
            @debugArgs "/p:PublishDir=$publishDirectory"
        if ($LASTEXITCODE -ne 0) {
            throw "Application publishing failed for $item"
        }
    }

    $sourceExe = Join-Path $publishDirectory "ExHyperV.exe"
    if (-not (Test-Path -LiteralPath $sourceExe)) {
        throw "Published application was not found: $sourceExe"
    }
    $consoleNativeDir = Join-Path $publishDirectory "native\freerdp"
    foreach ($requiredNative in @("ExHyperV.FreeRdp.dll", "sha256.json")) {
        if (-not (Test-Path -LiteralPath (Join-Path $consoleNativeDir $requiredNative))) {
            throw "Published desktop application is missing console native file: native\freerdp\$requiredNative"
        }
    }

    if ($PublishOnly) {
        $stagePath = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine($repoRoot, $StageDirectory))
        $stagePublish = Join-Path $stagePath 'publish'
        $stageTool = Join-Path $stagePath 'tool'
        $stageBrotli = Join-Path $stagePath 'brotli'
        $stageNotices = Join-Path $stagePath 'notices'
        if (Test-Path -LiteralPath $stagePath) {
            Remove-Item -LiteralPath $stagePath -Recurse -Force
        }
        New-Item -ItemType Directory -Path $stagePublish, $stageTool, $stageBrotli, $stageNotices -Force | Out-Null
        Copy-Item -Path (Join-Path $publishDirectory '*') -Destination $stagePublish -Recurse -Force

        if ($EmitSymbols) {
            $stageSymbols = Join-Path $stagePath 'symbols'
            New-Item -ItemType Directory -Path $stageSymbols -Force | Out-Null
            $stagePublishPrefix = $stagePublish.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
            $pdbFiles = @(Get-ChildItem -LiteralPath $stagePublish -Recurse -File -Filter '*.pdb')
            foreach ($pdb in $pdbFiles) {
                $relPath = $pdb.FullName.Substring($stagePublishPrefix.Length)
                $destPath = Join-Path $stageSymbols $relPath
                $destDir = Split-Path -Parent $destPath
                if ($destDir) { New-Item -ItemType Directory -Path $destDir -Force | Out-Null }
                Move-Item -LiteralPath $pdb.FullName -Destination $destPath -Force
            }
            if (-not (Test-Path -LiteralPath (Join-Path $stageSymbols 'ExHyperV.pdb'))) {
                throw "Expected AOT symbol file was not found in staged symbols: $(Join-Path $stageSymbols 'ExHyperV.pdb')"
            }
        }

        if ($IncludeNonAot) {
            $nonAotBuildDirectory = "$buildDirectory-nonaot"
            $nonAotPublishDirectory = Join-Path $nonAotBuildDirectory ("publish-" + [Guid]::NewGuid().ToString("N"))
            New-Item -ItemType Directory -Path $nonAotPublishDirectory -Force | Out-Null

            & $msbuild $projectPath /restore /t:Publish /nologo /nr:false '/clp:ErrorsOnly;Summary' "/p:Configuration=Release" `
                "/p:PublishAot=false" "/p:PublishTrimmed=false" "/p:GenerateSatelliteAssembliesForCore=true" `
                "/p:UseArtifactsOutput=true" "/p:ArtifactsPath=$nonAotBuildDirectory" "/p:Platform=$($definition.Platform)" `
                "/p:Version=$Version" `
                "/p:RuntimeIdentifier=$($definition.Runtime)" "/p:ExHyperVConsoleRuntime=$($definition.Runtime)" `
                "/p:ExHyperVConsolePackageMode=directory" `
                "/p:DebugType=portable" "/p:DebugSymbols=true" "/p:CopyOutputSymbolsToPublishDirectory=true" `
                "/p:PublishDir=$nonAotPublishDirectory"
            if ($LASTEXITCODE -ne 0) {
                throw "Non-AOT application publishing failed for $item"
            }
            foreach ($required in @('ExHyperV.exe', 'ExHyperV.dll', 'ExHyperV.pdb', 'ExHyperV.Core.pdb')) {
                if (-not (Test-Path -LiteralPath (Join-Path $nonAotPublishDirectory $required))) {
                    throw "Non-AOT publish output is missing required file: $required"
                }
            }
            $stageNonAot = Join-Path $stagePath 'nonaot'
            New-Item -ItemType Directory -Path $stageNonAot -Force | Out-Null
            Copy-Item -Path (Join-Path $nonAotPublishDirectory '*') -Destination $stageNonAot -Recurse -Force
        }

        $toolProject = Join-Path $repoRoot '.github/build/winui-publish/WinUI.Publish.csproj'
        & $msbuild $toolProject /restore /t:Build /nologo /nr:false /v:q /p:Configuration=Release /p:RestoreLockedMode=true /p:UseArtifactsOutput=true "/p:ArtifactsPath=$buildDirectory/tool"
        if ($LASTEXITCODE -ne 0) {
            throw "Native archive tool build failed for $item"
        }
        Copy-Item -Path (Join-Path $buildDirectory 'tool/bin/WinUI.Publish/release/*') -Destination $stageTool -Recurse -Force

        $assets = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $buildDirectory 'obj/ExHyperV.App/project.assets.json') | ConvertFrom-Json
        $pack = "Microsoft.NETCore.App.Runtime.NativeAOT.$($definition.Runtime)"
        $download = $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies | Where-Object name -eq $pack | Select-Object -First 1
        if (-not $download -or $download.version -notmatch '^\[([^,\]]+)') {
            throw "Cannot resolve the NativeAOT runtime pack for $item"
        }
        $packVersion = $Matches[1]
        $nativeLibDir = $assets.packageFolders.PSObject.Properties.Name | ForEach-Object {
            Join-Path $_ "$($pack.ToLowerInvariant())/$packVersion/runtimes/$($definition.Runtime)/native"
        } | Where-Object { Test-Path -LiteralPath (Join-Path $_ 'brotlidec.lib') } | Select-Object -First 1
        if (-not $nativeLibDir) {
            throw "The Brotli decoder was not found in $pack $packVersion"
        }
        $packRoot = (Get-Item -LiteralPath $nativeLibDir).Parent.Parent.Parent.FullName
        Copy-Item -LiteralPath (Join-Path $nativeLibDir 'brotlidec.lib') -Destination $stageBrotli -Force
        Copy-Item -LiteralPath (Join-Path $nativeLibDir 'brotlicommon.lib') -Destination $stageBrotli -Force
        Copy-Item -LiteralPath (Join-Path $packRoot 'LICENSE.TXT') -Destination $stageNotices -Force
        Copy-Item -LiteralPath (Join-Path $packRoot 'THIRD-PARTY-NOTICES.TXT') -Destination $stageNotices -Force
        Write-Host "Staged unsigned desktop build for $($definition.Runtime): $stagePath"
        continue
    }

    if ($EnableSigning) {
        & $singleFileSigningScript -FilePath $sourceExe
        if ($LASTEXITCODE -ne 0) { throw "Application signing failed for $item" }

        $nativeDlls = @(Get-ChildItem -LiteralPath $consoleNativeDir -File -Filter '*.dll' | Sort-Object Name)
        if ($nativeDlls.Count -eq 0) {
            throw "No console native DLLs found for signing in $consoleNativeDir"
        }
        $nativeHashes = [ordered]@{}
        foreach ($dll in $nativeDlls) {
            & $singleFileSigningScript -FilePath $dll.FullName
            if ($LASTEXITCODE -ne 0) { throw "Console native signing failed for $($dll.FullName)" }
            $nativeHashes[$dll.Name] = (Get-FileHash -Algorithm SHA256 -LiteralPath $dll.FullName).Hash
        }
        [System.IO.File]::WriteAllText((Join-Path $consoleNativeDir 'sha256.json'), ($nativeHashes | ConvertTo-Json))
    }
    $brotliQuality = if ($FastCompression) { 6 } else { 11 }
    $portableParams = @{
        MSBuild = $msbuild
        PublishDirectory = $publishDirectory
        WorkDirectory = $buildDirectory
        Architecture = $item
        Version = $Version
        NumericVersion = $numericVersion
        BrotliQuality = $brotliQuality
    }
    if ($prebuiltToolPath) {
        $portableParams.NativeArchiveToolPath = $prebuiltToolPath
        $portableParams.BrotliLibraryDirectory = $prebuiltBrotliDir
        $portableParams.DotNetNoticesDirectory = $prebuiltNoticesDir
    }
    & (Join-Path $PSScriptRoot 'Build-NativePortable.ps1') @portableParams
    $portableExe = Join-Path $buildDirectory 'portable/ExHyperV.exe'
    (Get-FileHash -Algorithm SHA256 -LiteralPath $sourceExe).Hash | Set-Content -LiteralPath (Join-Path $buildDirectory 'application.sha256') -Encoding ASCII
    if ($EnableSigning) {
        & $singleFileSigningScript -FilePath $portableExe
        if ($LASTEXITCODE -ne 0) { throw "Portable launcher signing failed for $item" }
    }

    $baseName = "ExHyperV_V${Version}_Setup_${item}"
    $arguments = @(
        "/DAppVersion=$Version",
        "/DNumericVersion=$numericVersion",
        "/DArchitecture=$($definition.InnoArchitecture)",
        "/DPublishDir=$publishDirectory",
        "/DOutputDirectory=$buildDirectory",
        "/DOutputBaseFilename=$baseName"
    )
    if ($FastCompression) {
        $arguments += "/DFastCompression=1"
    }
    if ($EnableSigning) {
        $shellPath = (Get-Process -Id $PID).Path
        if (-not $shellPath) {
            $shellPath = 'powershell.exe'
        }
        elseif ($shellPath -imatch '\\System32\\WindowsPowerShell\\v1\.0\\powershell\.exe$' -and [Environment]::Is64BitOperatingSystem) {
            $stream = [System.IO.File]::OpenRead($iscc)
            try {
                $reader = New-Object System.IO.BinaryReader($stream)
                $stream.Position = 0x3C
                $stream.Position = $reader.ReadInt32() + 4
                if ($reader.ReadUInt16() -eq 0x014C) {
                    $shellPath = $shellPath -ireplace '\\System32\\', '\Sysnative\'
                }
            }
            finally {
                $stream.Dispose()
            }
        }
        $escapedShell = $shellPath.Replace('$', '$$')
        $escapedSigningScript = $singleFileSigningScript.Replace('$', '$$')
        $signCommand = '$q' + $escapedShell + '$q -NoProfile -ExecutionPolicy Bypass -File $q' +
            $escapedSigningScript + '$q -FilePath $f'
        $arguments += "/DEnableSigning=1"
        $arguments += "/SExHyperVSign=$signCommand"
    }
    $arguments += $installerScript

    & $iscc @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Installer compilation failed for $item"
    }

    $installerPath = Join-Path $buildDirectory "$baseName.exe"
    if (-not (Test-Path -LiteralPath $installerPath)) {
        throw "Installer output was not found: $installerPath"
    }
    $portableName = "ExHyperV_V${Version}_${item}.exe"
    $builtFiles += Copy-Item -LiteralPath $portableExe -Destination (Join-Path $outputPath $portableName) -Force -PassThru
    $builtFiles += Copy-Item -LiteralPath $installerPath -Destination $outputPath -Force -PassThru
}

$builtFiles | Select-Object FullName, Length, LastWriteTime
