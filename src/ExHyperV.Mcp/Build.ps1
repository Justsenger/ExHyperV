#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidateSet('win-arm64', 'win-x64')][string]$Runtime,
    [string]$OutputDirectory,
    [switch]$FrameworkDependent,
    [ValidatePattern('^[0-9A-Za-z][0-9A-Za-z.-]*$')][string]$Version
)

$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
if (!$Runtime) {
    $architecture = $env:PROCESSOR_ARCHITEW6432
    if (!$architecture) { $architecture = $env:PROCESSOR_ARCHITECTURE }
    $Runtime = switch ($architecture) {
        'ARM64' { 'win-arm64' }
        'AMD64' { 'win-x64' }
        default { throw 'MCP 发布支持 Windows ARM64 和 x64。' }
    }
}
if (!$OutputDirectory) { $OutputDirectory = Join-Path $repo ".cache/mcp/$Runtime" }
$OutputDirectory = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
$rootPath = [IO.Path]::GetPathRoot($OutputDirectory)
$normalizedOut = $OutputDirectory.TrimEnd('\', '/')
$scriptDirectory = $PSScriptRoot.TrimEnd('\', '/')
$comparison = [StringComparison]::OrdinalIgnoreCase
if ([string]::Equals($normalizedOut, $rootPath.TrimEnd('\', '/'), $comparison) -or
    [string]::Equals($normalizedOut, $scriptDirectory, $comparison) -or
    $scriptDirectory.StartsWith("$normalizedOut\", $comparison) -or
    $normalizedOut.StartsWith("$scriptDirectory\", $comparison)) {
    throw "Protected output directory: $OutputDirectory"
}
$cache = Join-Path $repo '.cache'
$isManagedOutput = $normalizedOut.StartsWith("$cache\", $comparison)
# Reject junctions and symlinks that could redirect delivery or cache cleanup.
for ($directory = [IO.DirectoryInfo]::new($normalizedOut); $directory; $directory = $directory.Parent) {
    $item = Get-Item -LiteralPath $directory.FullName -Force -ErrorAction SilentlyContinue
    if ($item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Output path contains a reparse point: $($directory.FullName)"
    }
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
if (!(Test-Path -LiteralPath $vswhere)) { throw '此构建脚本使用 Visual Studio 2026 或对应 Build Tools 的 MSBuild。' }
$msbuild = @(& $vswhere -latest -products '*' -version '[18.0,19.0)' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe') | Select-Object -First 1
if (!$msbuild) { throw '请安装 VS 2026 MSBuild。' }
$selfContained = (!$FrameworkDependent).ToString().ToLowerInvariant()
$build = Join-Path ([IO.Path]::GetTempPath()) "exhyperv-mcp-stage-$([guid]::NewGuid())"
$stage = Join-Path $build 'publish'
[IO.Directory]::CreateDirectory($stage) | Out-Null
try {
    $versionArgs = @()
    if ($Version) { $versionArgs += "/p:Version=$Version" }
    & $msbuild (Join-Path $PSScriptRoot 'ExHyperV.Mcp.csproj') @versionArgs /restore /t:Publish /warnaserror /nologo /nr:false `
        /p:Configuration=Release "/p:RuntimeIdentifier=$Runtime" "/p:SelfContained=$selfContained" `
        /p:RestoreLockedMode=true /p:UseArtifactsOutput=true "/p:ArtifactsPath=$(Join-Path $build 'artifacts')" `
        "/p:PublishDir=$stage" '/clp:ErrorsOnly;Summary'
    if ($LASTEXITCODE -ne 0) { throw "MCP 构建失败，退出码 $LASTEXITCODE。" }

    # Consolidate the published documents, preserving the upstream texts verbatim.
    $utf8 = [Text.UTF8Encoding]::new($false)
    $noticesPath = Join-Path $stage 'THIRD-PARTY-NOTICES.txt'
    $notices = [IO.File]::ReadAllText($noticesPath)
    foreach ($name in @('ModelContextProtocol.txt', 'SharpZipLib.txt', 'HvRDP.txt')) {
        $path = Join-Path $stage "licenses/$name"
        $notices = $notices.Replace("licenses/$name", "the $name appendix below")
        $notices += "`r`n----- $name -----`r`n" + [IO.File]::ReadAllText($path)
        [IO.File]::Delete($path)
    }
    [IO.File]::WriteAllText($noticesPath, $notices, $utf8)
    [IO.Directory]::Delete((Join-Path $stage 'licenses'))
    foreach ($name in @('SharpZipLib.txt', 'HvRDP.txt')) {
        $coreNotice = Join-Path $stage "ThirdPartyNotices/$name"
        $sourceNotice = Join-Path $repo "src/ExHyperV.Core/ThirdPartyNotices/$name"
        if ((Get-FileHash -LiteralPath $coreNotice).Hash -ne (Get-FileHash -LiteralPath $sourceNotice).Hash) {
            throw "Unexpected $name notice in the publish output."
        }
        [IO.File]::Delete($coreNotice)
    }
    [IO.Directory]::Delete((Join-Path $stage 'ThirdPartyNotices'))

    $guide = Join-Path $stage 'README.md'
    $zhGuide = Join-Path $stage 'README_zh.md'
    $sections = foreach ($entry in @(@('zh', $zhGuide), @('en', $guide))) {
        $body = [IO.File]::ReadAllText($entry[1]).Replace('](README.md)', '](#en)').Replace('](README_zh.md)', '](#zh)')
        $body = $body -replace '(?m)^\*\*(Standalone Windows download|下载 Windows 独立版)\*\*.*\r?\n', ''
        $body = $body -replace '(?s)<!-- source-only -->.*?<!-- /source-only -->\r?\n', ''
        '<a id="' + $entry[0] + '"></a>' + "`r`n`r`n" + $body
    }
    [IO.File]::WriteAllText($guide, ($sections -join "`r`n"), $utf8)
    [IO.File]::Delete($zhGuide)

    [IO.Directory]::CreateDirectory($OutputDirectory) | Out-Null
    if ($isManagedOutput) {
        Get-ChildItem -LiteralPath $OutputDirectory -Force | Remove-Item -Recurse -Force
    }
    Get-ChildItem -LiteralPath $stage -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $OutputDirectory -Recurse -Force
    }
}
finally {
    Remove-Item -LiteralPath $build -Recurse -Force
}
Write-Host (Join-Path $OutputDirectory 'ExHyperV.Mcp.exe')
