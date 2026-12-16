#Requires -Version 7.0
# Reproduce the two incremental-build failure modes without editing a developer's working files.
[CmdletBinding()]
param(
    [ValidateSet('ARM64','x64')][string]$Platform = 'ARM64',
    [ValidateSet('Debug','Release')][string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild = & $vswhere -latest -products '*' -version '[18.0,19.0)' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' | Select-Object -First 1
if (!$msbuild) { throw 'Visual Studio 2026 MSBuild is required.' }

$root = Join-Path $repo ('.cache/build-probe-' + [guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -Path $root -ItemType Directory -ErrorAction Stop | Out-Null
$work = Join-Path $root 'work'
$files = & git -C $repo -c core.quotePath=false ls-files --cached --others --exclude-standard -- global.json .editorconfig .github/build/winui-publish 'src/Directory.Build.*' src/ExHyperV.App src/ExHyperV.Core
if ($LASTEXITCODE) { throw 'Cannot enumerate project inputs.' }
foreach ($file in $files) {
    $source = Join-Path $repo $file
    if (![IO.File]::Exists($source)) { continue }
    $target = Join-Path $work $file
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    [IO.File]::Copy($source, $target)
}

$core = Join-Path $work 'src/ExHyperV.Core'
$app = Join-Path $work 'src/ExHyperV.App'
$flags = @('/nologo', '/nr:false', '/v:m', "/p:Platform=$Platform", "/p:Configuration=$Configuration")
# The IDE builds referenced projects itself. Keep both in the same configuration for this standalone probe.
$ide = @('/p:BuildingInsideVisualStudio=true', '/p:BuildProjectReferences=false', '/p:ShouldUnsetParentConfigurationAndPlatform=false')

function Invoke-ProbeBuild([string]$step, [string]$project, [string[]]$options) {
    $log = Join-Path $root "$step.log"
    Write-Host "$step  $log"
    & $msbuild $project @flags @options > $log 2>&1
    if ($LASTEXITCODE) {
        Get-Content -LiteralPath $log -Tail 10
        throw "Build failed at $step. See $log"
    }
}

$coreProject = Join-Path $core 'ExHyperV.Core.csproj'
$appProject = Join-Path $app 'ExHyperV.App.csproj'
Invoke-ProbeBuild 'core' $coreProject @('/restore','/t:Build')
Invoke-ProbeBuild 'restore' $appProject @('/t:Restore')
$page = Join-Path $app 'UI/Pages/Host/HostPage.xaml'
$original = [IO.File]::ReadAllText($page)
$markup = $original -replace '(</Grid>\s*</Page>\s*)$', '<Grid x:Name="BuildProbeElement"/>$1'
if ($markup -eq $original) { throw 'HostPage.xaml no longer has a root Grid.' }
[IO.File]::WriteAllText($page, $markup)
Invoke-ProbeBuild 'baseline' $appProject ($ide + '/t:Build')

$generated = @(Get-ChildItem (Join-Path $app 'obj') -Filter 'HostPage.g.cs' -Recurse)
if ($generated.Count -ne 1 -or ![IO.File]::ReadAllText($generated[0].FullName).Contains('BuildProbeElement')) {
    throw 'Baseline XAML was not compiled.'
}
# A new Core type must be visible to App without building any special desktop-only Core beforehand.
[IO.File]::WriteAllText((Join-Path $core 'BuildProbe.cs'), 'namespace ExHyperV; internal sealed class BuildProbe { }')
[IO.File]::WriteAllText((Join-Path $app 'BuildProbe.cs'), 'namespace ExHyperV.App; internal static class UseProbe { internal static System.Type Value => typeof(global::ExHyperV.BuildProbe); }')
Invoke-ProbeBuild 'changed-core' $coreProject @('/t:Build')
[IO.File]::WriteAllText($page, $original)
Invoke-ProbeBuild 'design-time' $appProject ($ide + @('/p:DesignTimeBuild=true','/t:ResolveReferences;DesignTimeMarkupCompilation'))
$designFile = [IO.Path]::ChangeExtension($generated[0].FullName, 'i.cs')
if (!(Test-Path -LiteralPath $designFile) -or
    [IO.File]::ReadAllText($designFile).Contains('BuildProbeElement')) {
    throw 'The design-time compiler did not refresh the changed page.'
}
Invoke-ProbeBuild 'incremental' $appProject ($ide + '/t:Build')
if ([IO.File]::ReadAllText($generated[0].FullName).Contains('BuildProbeElement')) {
    throw 'Incremental build retained a removed XAML control.'
}
# Retain only the logs after successful verification.
if ((Resolve-Path -LiteralPath $work).Path -eq (Join-Path $root 'work') -and
    (Split-Path -Parent $root) -eq (Join-Path $repo '.cache') -and
    (Split-Path -Leaf $root) -match '^build-probe-[0-9a-f]{8}$') {
    Remove-Item -LiteralPath $work -Recurse -Force
}
Write-Host "PASS $Configuration|$Platform"
