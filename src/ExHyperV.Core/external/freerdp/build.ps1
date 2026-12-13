param(
    [Parameter(Mandatory)][string]$DependencyRoot,
    [Parameter(Mandatory)][string]$DependencyPrefix,
    [Parameter(Mandatory)][string]$WorkDirectory,
    [ValidateSet('arm64','x64')][string]$Architecture='arm64',
    [switch]$ReuseBuiltDependencies
)
$ErrorActionPreference='Stop'
function Get-NormalizedPath([string]$Path) {
    $providerPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    return [IO.Path]::GetFullPath($providerPath).Replace('\', '/')
}
function Test-PathOverlap([string]$First, [string]$Second) {
    $firstTree = $First.TrimEnd('/') + '/'
    $secondTree = $Second.TrimEnd('/') + '/'
    return $firstTree.StartsWith($secondTree, [StringComparison]::OrdinalIgnoreCase) -or
        $secondTree.StartsWith($firstTree, [StringComparison]::OrdinalIgnoreCase)
}
function Assert-NoReparsePoint([string]$Path) {
    # A junction or symlink can make two lexically separate paths share a tree.
    while ($Path) {
        if ((Test-Path -LiteralPath $Path) -and
            ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "FreeRDP build paths cannot traverse a reparse point: $Path"
        }
        $Path = Split-Path -LiteralPath $Path
    }
}

$dep=Get-NormalizedPath (Resolve-Path -LiteralPath $DependencyRoot).Path
$sourcePrefix=Get-NormalizedPath (Resolve-Path -LiteralPath $DependencyPrefix).Path
$work=Get-NormalizedPath $WorkDirectory
$prefix=Get-NormalizedPath "$work/prefix"
$source=Get-NormalizedPath "$work/freerdp-source"
$build=Get-NormalizedPath "$work/freerdp"
$out=Get-NormalizedPath (Join-Path $work ('package-'+[Guid]::NewGuid().ToString('N')))
$opensslSource=Get-NormalizedPath "$work/openssl-source"
$opensslBuild=Get-NormalizedPath "$work/openssl-build"
$bridge=Get-NormalizedPath "$work/bridge"
$checks=Get-NormalizedPath "$work/checks"
$buildPaths=@($work, $prefix, $source, $build, $out, $opensslSource, $opensslBuild, $bridge, $checks)
foreach ($referencePath in @($dep, $sourcePrefix)) {
    Assert-NoReparsePoint $referencePath
    foreach ($buildPath in $buildPaths) {
        if (Test-PathOverlap $buildPath $referencePath) {
            throw "Use a dedicated build directory separate from the dependency root and prefix: $buildPath overlaps $referencePath"
        }
    }
}
foreach ($buildPath in $buildPaths) {
    Assert-NoReparsePoint $buildPath
}
$upstream="$dep/upstream"
$freerdpRevision='33f6855f60d934596fcd4de2f241e2d18235486a'
$resolvedCommit=(& git -C $upstream rev-parse --verify ($freerdpRevision + '^{commit}') 2>$null)
if($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($resolvedCommit) -or $resolvedCommit.Trim() -ne 'f7bb5b712d625c4213db35ec2b3d2688cf971ff7'){
    throw 'Expected the pinned FreeRDP 3.34.2 source.'
}
$vmConnectPatch=Join-Path $PSScriptRoot 'patches/freerdp-vmconnect-accept-rdp.patch'
if(!(Test-Path -LiteralPath $vmConnectPatch)){throw "Missing FreeRDP patch: $vmConnectPatch"}
$rdpgfx11xPatch=Join-Path $PSScriptRoot 'patches/freerdp-rdpgfx-11x-without-scaling.patch'
if(!(Test-Path -LiteralPath $rdpgfx11xPatch)){throw "Missing FreeRDP patch: $rdpgfx11xPatch"}
$vmConnectAutoLogonPatch=Join-Path $PSScriptRoot 'patches/freerdp-vmconnect-autologon.patch'
if(!(Test-Path -LiteralPath $vmConnectAutoLogonPatch)){throw "Missing FreeRDP patch: $vmConnectAutoLogonPatch"}
$llvm="$dep/tools/llvm-mingw-20261020-ucrt-aarch64/bin"
$cmake="$dep/tools/cmake-4.4.4-windows-arm64/bin/cmake.exe"
# Runtime defaults must describe the distributable application, not a developer's
# staging directory. Actual files are installed only under $work below.
$runtimePrefix='C:/Program Files/ExHyperV/console-native'
New-Item -ItemType Directory -Force $work | Out-Null
if(!(Test-Path -LiteralPath $prefix)){Copy-Item -LiteralPath $sourcePrefix -Destination $prefix -Recurse}
$triple=if($Architecture -eq 'arm64'){'aarch64'}else{'x86_64'}
$machine=if($Architecture -eq 'arm64'){0xaa64}else{0x8664}
$toolchain="$work/toolchain.cmake"
@"
set(CMAKE_SYSTEM_NAME Windows)
set(CMAKE_SYSTEM_PROCESSOR $triple)
set(CMAKE_C_COMPILER "$llvm/$triple-w64-mingw32-clang.exe")
set(CMAKE_CXX_COMPILER "$llvm/$triple-w64-mingw32-clang++.exe")
set(CMAKE_RC_COMPILER "$llvm/$triple-w64-mingw32-windres.exe")
set(CMAKE_MAKE_PROGRAM "$llvm/mingw32-make.exe" CACHE FILEPATH "")
set(CMAKE_C_FLAGS_INIT "-D__STDC_NO_THREADS__=1")
"@ | Set-Content -LiteralPath $toolchain
function Run([string]$Name,[string[]]$Arguments){
    $previous=$ErrorActionPreference;$ErrorActionPreference='Continue'
    try{& $cmake @Arguments *> "$work/$Name.log";$code=$LASTEXITCODE}finally{$ErrorActionPreference=$previous}
    Set-Content -LiteralPath "$work/$Name.exit" -Value $code
    if($code -ne 0){Get-Content "$work/$Name.log" -Tail 35;throw "$Name failed ($code)."}
}
function RunTool([string]$Name,[string]$Executable,[string[]]$Arguments){
    $previous=$ErrorActionPreference;$ErrorActionPreference='Continue'
    try{& $Executable @Arguments *> "$work/$Name.log";$code=$LASTEXITCODE}finally{$ErrorActionPreference=$previous}
    Set-Content -LiteralPath "$work/$Name.exit" -Value $code
    if($code -ne 0){Get-Content "$work/$Name.log" -Tail 35;throw "$Name failed ($code)."}
}

function Build-Dependencies {
# Rebuild OpenSSL rather than copying DLLs containing the supplier's local prefix.
# Relative source/compiler names also keep buildinf's embedded CFLAGS portable;
# putting an absolute -ffile-prefix-map argument there would disclose it again.
if(!(Test-Path -LiteralPath $opensslSource)){Copy-Item -LiteralPath "$dep/openssl-openssl-3.5.9" -Destination $opensslSource -Recurse}
@'
my %targets = (
    "exhyperv-mingw-arm64" => {
        inherit_from => [ "mingw-common" ],
        CC => "aarch64-w64-mingw32-clang", AR => "llvm-ar",
        RANLIB => "llvm-ranlib", RC => "aarch64-w64-mingw32-windres",
        sys_id => "MINGW64", bn_ops => add("SIXTY_FOUR_BIT"),
        asm_arch => 'aarch64', uplink_arch => undef,
        perlasm_scheme => "win64", shared_rcflag => "", multilib => "arm64",
    },
);
'@ | Set-Content -LiteralPath "$opensslSource/Configurations/99-exhyperv.conf"
$perl="$dep/tools/perl/perl/bin/perl.exe"
$make="$dep/tools/perl/c/bin/gmake.exe"
$gitRoot=Split-Path (Split-Path (Get-Command git.exe -ErrorAction Stop).Source)
$shellBin=Join-Path $gitRoot 'usr/bin'
if(!(Test-Path -LiteralPath "$shellBin/sh.exe")){throw 'OpenSSL needs the Unix tools shipped with Git for Windows.'}
$previousPath=$env:PATH
$previousPerlOptions=$env:PERL5OPT
$previousPerlLibrary=$env:PERL5LIB
# Strawberry Perl uses Windows separators, while OpenSSL's MinGW makefiles use
# Unix syntax. Adapt path formatting for these build subprocesses only.
@'
package ExHyperVForwardPaths;
use strict;
use warnings;
use File::Spec;
for my $name (qw(canonpath catdir catfile rel2abs abs2rel)) {
    my $original = File::Spec->can($name);
    no strict 'refs';
    no warnings 'redefine';
    *{"File::Spec::$name"} = sub {
        my $path = $original->(@_);
        $path =~ tr!\\!/!;
        return $path;
    };
}
1;
'@ | Set-Content -LiteralPath "$work/ExHyperVForwardPaths.pm"
try {
    $env:PATH="$llvm;$dep/tools/perl/perl/bin;$dep/tools/perl/c/bin;$shellBin;$previousPath"
    $env:PERL5LIB=$work
    $env:PERL5OPT='-MExHyperVForwardPaths'
    New-Item -ItemType Directory -Force $opensslBuild | Out-Null
    Push-Location $opensslBuild
    try {
        $opensslTarget=if($Architecture -eq 'arm64'){'exhyperv-mingw-arm64'}else{'mingw64'}
        $opensslTrim=@(
            'no-asm','no-tests','no-docs','no-apps','no-demos','no-h3demo','no-hqinterop',
            'no-quic','no-http','no-cmp','no-cms','no-ct','no-ocsp','no-ts','no-srp','no-srtp','no-sctp','no-rfc3779','no-gost',
            'no-ml-dsa','no-ml-kem','no-slh-dsa',
            'no-sm2','no-sm3','no-sm4','no-aria','no-camellia','no-seed','no-bf','no-cast','no-idea','no-mdc2','no-rc2','no-rc5',
            'no-whirlpool','no-rmd160','no-blake2','no-siphash','no-scrypt','no-argon2',
            'no-engine','no-async','no-comp','no-dso','no-ui-console','no-ssl-trace','no-filenames','no-autoload-config','no-capieng','no-padlockeng','no-loadereng','no-winstore'
        )
        RunTool 'openssl-configure' $perl (@('../openssl-source/Configure',$opensslTarget)+$opensslTrim+@('shared',
            '-Os','-ffunction-sections','-fdata-sections','-Wl,--gc-sections',
            "--prefix=$runtimePrefix","--openssldir=$runtimePrefix/ssl",'--libdir=lib',
            "CC=$triple-w64-mingw32-clang",'AR=llvm-ar','RANLIB=llvm-ranlib',"RC=$triple-w64-mingw32-windres"))
        $jobs = [string][Math]::Max(4, [Environment]::ProcessorCount)
        RunTool 'openssl-build' $make @('-j',$jobs,'build_libs','PERL=perl')
    } finally {Pop-Location}
} finally {$env:PATH=$previousPath;$env:PERL5OPT=$previousPerlOptions;$env:PERL5LIB=$previousPerlLibrary}
# Keep installation separate from runtime defaults. The existing prefix supplies
# zlib; replace only the rebuilt OpenSSL libraries and its generated/public headers.
Get-ChildItem -LiteralPath $opensslBuild -File -Filter 'lib*-3*.dll' | Copy-Item -Destination "$prefix/bin"
foreach($name in @('libcrypto.dll.a','libssl.dll.a')){Copy-Item -LiteralPath "$opensslBuild/$name" -Destination "$prefix/lib"}
Get-ChildItem -LiteralPath "$opensslSource/include/openssl" -File -Filter '*.h' | Copy-Item -Destination "$prefix/include/openssl"
Get-ChildItem -LiteralPath "$opensslBuild/include/openssl" -File -Filter '*.h' | Copy-Item -Destination "$prefix/include/openssl"

if(Test-Path -LiteralPath $source){
    Assert-NoReparsePoint $source
    Remove-Item -LiteralPath $source -Recurse -Force
}
RunTool 'freerdp-checkout' 'git.exe' @('clone','--quiet','--shared','--no-checkout',$upstream,$source)
RunTool 'freerdp-reset' 'git.exe' @('-C',$source,'checkout','--quiet',$freerdpRevision)
# Apply patches on the isolated work copy so the reference dependency tree stays
# clean and Windows PowerShell 5.1 never aborts on check stderr.
RunTool 'freerdp-patch' 'git.exe' @('-C',$source,'apply','--whitespace=nowarn',$vmConnectPatch)
RunTool 'freerdp-patch-rdpgfx' 'git.exe' @('-C',$source,'apply','--whitespace=nowarn',$rdpgfx11xPatch)
RunTool 'freerdp-patch-autologon' 'git.exe' @('-C',$source,'apply','--whitespace=nowarn',$vmConnectAutoLogonPatch)

$options=@('--preset','minimal-library','-S',$source,'-B',$build,'-G','MinGW Makefiles',
    "-DCMAKE_TOOLCHAIN_FILE=$toolchain","-DCMAKE_INSTALL_PREFIX=$runtimePrefix","-DCMAKE_PREFIX_PATH=$prefix",'-DCMAKE_BUILD_TYPE=MinSizeRel',
    '-DCMAKE_C_FLAGS=-D__STDC_NO_THREADS__=1 -UWINPR_DEFINE_ATTR_NODISCARD -Wno-pre-c23-compat -ffunction-sections -fdata-sections',
    '-DCMAKE_SHARED_LINKER_FLAGS=-Wl,--gc-sections','-DCMAKE_POLICY_VERSION_MINIMUM=3.5',
    '-DWITH_OPENSSL=ON','-DWITH_MBEDTLS=OFF',"-DOPENSSL_ROOT_DIR=$prefix",'-DWITH_CLIENT_COMMON=ON','-DWITH_CLIENT_WINDOWS=OFF','-DWITH_CLIENT_SDL=OFF',
    '-DWITH_SERVER=OFF','-DWITH_WINPR_TOOLS=OFF','-DWITH_NATIVE_SSPI=ON','-DBUILD_TESTING=OFF','-DWITH_MANPAGES=OFF','-DWITH_CHANNELS=ON',
    '-DWITH_SMARTCARD_EMULATE=OFF','-DWITH_KRB5=OFF','-DWITH_MEDIA_FOUNDATION=ON','-DWITH_GFX_AZURE=ON','-DUSE_UNWIND=OFF','-DWITH_WINMM=OFF')
foreach($channel in Get-ChildItem -LiteralPath "$source/channels" -Directory){if(Test-Path -LiteralPath "$($channel.FullName)/ChannelOptions.cmake"){
    $enabled=if($channel.Name -in @('drdynvc','disp','rdpgfx','cliprdr','rdpsnd','audin','rdpdr','rail')){'ON'}else{'OFF'}
    $options+="-DCHANNEL_$($channel.Name.ToUpperInvariant())=$enabled"
    $options+="-DCHANNEL_$($channel.Name.ToUpperInvariant())_CLIENT=$enabled"
    $options+="-DCHANNEL_$($channel.Name.ToUpperInvariant())_SERVER=OFF"
}}
Run 'freerdp-configure' $options
Run 'freerdp-build' @('--build',$build,'-j',[string][Math]::Max(4,[Environment]::ProcessorCount))
Run 'freerdp-install' @('--install',$build,'--prefix',$prefix)
}

# A bridge-only rebuild is valid when all stripped dependency DLLs still match
# the previously packaged dependency manifest for the selected architecture.
$zip=Join-Path $PSScriptRoot "runtimes/win-$Architecture/console-native.zip"
if($ReuseBuiltDependencies){
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive=[IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $reader=[IO.StreamReader]::new($archive.GetEntry('sha256.json').Open())
        try { $previousHashes=$reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $archive.Dispose() }
} else { Build-Dependencies }
Run 'bridge-configure' @('-S',$PSScriptRoot,'-B',$bridge,'-G','MinGW Makefiles',"-DCMAKE_TOOLCHAIN_FILE=$toolchain","-DCMAKE_PREFIX_PATH=$prefix",'-DCMAKE_BUILD_TYPE=MinSizeRel','-DCMAKE_C_FLAGS=-ffunction-sections -fdata-sections','-DCMAKE_SHARED_LINKER_FLAGS=-Wl,--gc-sections')
Run 'bridge-build' @('--build',$bridge,'-j',[string][Math]::Max(4,[Environment]::ProcessorCount))
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item -LiteralPath "$bridge/ExHyperV.FreeRdp.dll" -Destination $out
$queue=[Collections.Generic.Queue[string]]::new();$queue.Enqueue((Join-Path $out 'ExHyperV.FreeRdp.dll'))
$seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
while($queue.Count){
    $file=$queue.Dequeue();$bytes=[IO.File]::ReadAllBytes($file);$pe=[BitConverter]::ToInt32($bytes,0x3c)
    if([BitConverter]::ToUInt16($bytes,$pe+4) -ne $machine){throw "Architecture mismatch: $file"}
    $imports=& "$llvm/llvm-readobj.exe" --coff-imports $file
    if($LASTEXITCODE -ne 0){throw "Cannot inspect imports: $file"}
    foreach($line in $imports){if($line -match '^\s+Name: (.+\.dll)$'){
        $name=$Matches[1];if(!$seen.Add($name)){continue}
        $dll=@("$prefix/bin/$name","$llvm/$name") | Where-Object {Test-Path -LiteralPath $_} | Select-Object -First 1
        if($dll){$target=Join-Path $out $name;Copy-Item -LiteralPath $dll -Destination $target;$queue.Enqueue($target)}
        elseif(!(Test-Path -LiteralPath (Join-Path ([Environment]::SystemDirectory) $name)) -and $name -notmatch '^(api|ext)-ms-'){throw "Unresolved dependency: $name"}
    }}
}
RunTool 'strip-all' "$llvm/llvm-strip.exe" (@('--strip-all')+@(Get-ChildItem -LiteralPath $out -Filter '*.dll' -File | Select-Object -ExpandProperty FullName))
# Reject development roots in actual payload strings before creating a package.
$privateRoots=@($dep,$work,$PSScriptRoot,[Environment]::GetFolderPath('UserProfile')) |
    Where-Object {$_} | ForEach-Object {$_.Replace('\','/');$_.Replace('/','\')} | Sort-Object -Unique
foreach($dll in Get-ChildItem -LiteralPath $out -Filter '*.dll' -File){
    $bytes=[IO.File]::ReadAllBytes($dll.FullName)
    foreach($encoding in @([Text.Encoding]::GetEncoding(28591),[Text.Encoding]::Unicode,[Text.Encoding]::BigEndianUnicode)){
        $text=$encoding.GetString($bytes)
        foreach($privateRoot in $privateRoots){
            if($text.IndexOf($privateRoot,[StringComparison]::OrdinalIgnoreCase) -ge 0){throw "Development path remains in $($dll.Name). Package not written."}
        }
    }
}
Copy-Item -LiteralPath "$upstream/LICENSE" -Destination "$out/LICENSE-FreeRDP.txt"
Copy-Item -LiteralPath "$dep/openssl-openssl-3.5.9/LICENSE.txt" -Destination "$out/LICENSE-OpenSSL.txt"
Copy-Item -LiteralPath "$dep/zlib/LICENSE" -Destination "$out/LICENSE-zlib.txt"
Copy-Item -LiteralPath "$PSScriptRoot/LICENSE-IronRDP-MIT.txt" -Destination $out
$hashes=[ordered]@{}
Get-ChildItem -LiteralPath $out -Filter '*.dll' -File | Sort-Object Name | ForEach-Object{$hashes[$_.Name]=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
if($ReuseBuiltDependencies){
    foreach($name in $hashes.Keys){
        if($name -ne 'ExHyperV.FreeRdp.dll' -and $hashes[$name] -ne $previousHashes.$name){
            throw "Cached dependency differs from reviewed package: $name"
        }
    }
}
[IO.File]::WriteAllText("$out/sha256.json",($hashes|ConvertTo-Json))
New-Item -ItemType Directory -Force $checks | Out-Null
Copy-Item -LiteralPath "$bridge/ExHyperV.FreeRdpChecks.exe" -Destination $checks
Get-ChildItem -LiteralPath $out -Filter '*.dll' | Copy-Item -Destination $checks
RunTool 'selftest' "$checks/ExHyperV.FreeRdpChecks.exe" @()
$zip=Join-Path $PSScriptRoot "runtimes/win-$Architecture/console-native.zip"
$sevenZip = Get-Command 7z.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (!$sevenZip) { $sevenZip = Join-Path $env:ProgramFiles '7-Zip/7z.exe' }
if (Test-Path -LiteralPath $sevenZip) {
    # Build a new archive so an obsolete DLL cannot survive an update.
    $stagingZip = Join-Path $work ("console-" + [guid]::NewGuid().ToString('N') + '.zip')
    try {
        & $sevenZip a -tzip -mm=Deflate -mx=9 -mfb=258 -mpass=15 $stagingZip "$out/*"
        if ($LASTEXITCODE) { throw "FreeRDP archive compression failed ($LASTEXITCODE)" }
        Copy-Item -LiteralPath $stagingZip -Destination $zip -Force
    } finally {
        if (Test-Path -LiteralPath $stagingZip) { Remove-Item -LiteralPath $stagingZip }
    }
} else {
    Compress-Archive -Path "$out/*" -DestinationPath $zip -CompressionLevel Optimal -Force
}
Write-Output "FreeRDP bridge built and offline checks passed: $zip"
