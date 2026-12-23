param($line)
$ErrorActionPreference = 'Stop'
$q = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($line)))
function Assert-Path($value) {
    if ($value -notmatch '^[a-zA-Z]:\\' -or $value.Substring(2).Contains(':')) { throw 'Local path required' }
    $full = [IO.Path]::GetFullPath($value)
    $part = [IO.Path]::GetPathRoot($full)
    foreach ($name in $full.Substring(3).Split('\')) {
        if (!$name) { continue }
        $part = [IO.Path]::Combine($part,$name)
        if ([IO.File]::Exists($part) -or [IO.Directory]::Exists($part)) {
            if ([IO.File]::GetAttributes($part) -band [IO.FileAttributes]::ReparsePoint) { throw 'Link' }
        }
    }
    return $full
}
function Get-Tree($path,$relative) {
    $null = Assert-Path $path
    $item = Get-Item -LiteralPath $path -Force
    if (++$script:count -gt 10000) { throw 'Entry limit' }
    if ($item.PSIsContainer) {
        if (!$q.recursive) { throw 'Recursive required' }
        @{name=$relative;directory=$true;size=0}
        foreach ($child in [IO.Directory]::EnumerateFileSystemEntries($path)) {
            Get-Tree $child ([IO.Path]::Combine($relative,[IO.Path]::GetFileName($child)))
        }
    } else {
        $script:total += $item.Length
        if ($script:total -gt 4GB) { throw 'Size limit' }
        @{name=$relative;directory=$false;size=$item.Length}
    }
}
function Get-Digest($file) {
    $hash = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($file)
    try { return [BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','') }
    finally { $stream.Dispose(); $hash.Dispose() }
}
$path = Assert-Path $q.path
$result = @{}
switch ($q.op) {
    'list' {
        $script:total = 0L
        $script:count = 0
        $result.entries = @(Get-Tree $path '')
    }
    'mkdir' { $null = [IO.Directory]::CreateDirectory($path) }
    'begin' {
        if (!$q.overwrite -and [IO.File]::Exists($path)) { throw 'Exists' }
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
        $file = [IO.File]::Open((Assert-Path $q.temp),'CreateNew','Write','None')
        $file.Dispose()
    }
    'append' {
        $file = [IO.File]::Open($path,'Append','Write','None')
        try {
            if ($file.Length -ne $q.offset) { throw 'Offset' }
            $bytes = [Convert]::FromBase64String($q.data)
            $file.Write($bytes,0,$bytes.Length)
        } finally { $file.Dispose() }
    }
    'read' {
        $file = [IO.File]::OpenRead($path)
        try {
            $file.Position = $q.offset
            $bytes = New-Object byte[] $q.length
            $n = $file.Read($bytes,0,$bytes.Length)
            $result.data = [Convert]::ToBase64String($bytes,0,$n)
        } finally { $file.Dispose() }
    }
    'hash' { $result.hash = Get-Digest $path }
    'commit' {
        $temp = Assert-Path $q.temp
        if ($q.overwrite -and [IO.File]::Exists($path)) { [IO.File]::Replace($temp,$path,$null) }
        else { [IO.File]::Move($temp,$path) }
    }
    'discard' { [IO.File]::Delete($path) }
    default { throw 'Invalid operation' }
}
[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $result -Depth 5 -Compress)))
