$ErrorActionPreference = 'Stop'
$repo = Join-Path $PSScriptRoot '../..'
$buildScript = Join-Path $repo 'src/ExHyperV.Core/external/freerdp/build.ps1'
$fixture = Join-Path $repo ('.freerdp-path-test-' + [guid]::NewGuid().ToString('N'))
$dep = Join-Path $fixture 'dependencies'
$prefix = Join-Path $fixture 'sdk'
$work = Join-Path $fixture 'dependencies-build'
$nestedPrefix = Join-Path $work 'freerdp-source/sdk'
$dirs = @($fixture, $dep, $prefix, $work, (Split-Path -Parent $nestedPrefix), $nestedPrefix)
$created = [Collections.Generic.List[string]]::new()

# Stop before any build or recursive deletion after the path checks pass.
function git { throw 'Reached upstream verification' }

function Assert-BuildPath([string]$DependencyRoot, [string]$DependencyPrefix, [string]$WorkDirectory, [string]$Expected) {
    try {
        & $buildScript -DependencyRoot $DependencyRoot -DependencyPrefix $DependencyPrefix -WorkDirectory $WorkDirectory
    }
    catch {
        if ($_.Exception.Message -like "$Expected*") { return }
        throw
    }
    throw "Build path did not produce the expected result: $WorkDirectory"
}

try {
    foreach ($directory in $dirs) {
        $created.Add((New-Item -ItemType Directory -Path $directory).FullName)
    }
    $overlap = 'Use a dedicated build directory separate from the dependency root and prefix'
    Assert-BuildPath $dep $prefix $dep $overlap
    Assert-BuildPath $dep $prefix (Join-Path $dep 'out') $overlap
    Assert-BuildPath $dep $prefix $fixture $overlap
    Assert-BuildPath $dep $prefix (Join-Path $prefix 'bin') $overlap
    Assert-BuildPath $dep $nestedPrefix $work $overlap
    Assert-BuildPath $dep $prefix (Join-Path $work '../sdk') $overlap
    Assert-BuildPath $dep $prefix $work 'Reached upstream verification'
    Write-Host 'FreeRDP build path regression checks passed'
}
finally {
    $created.Reverse()
    foreach ($directory in $created) {
        Remove-Item -LiteralPath $directory
    }
}
