$ErrorActionPreference = 'Stop'
$dir = (Get-Location).Path
$q = ConvertFrom-Json ([IO.File]::ReadAllText("$dir\request.json"))
$bootstrap = @'
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$q = ConvertFrom-Json ([IO.File]::ReadAllText((Join-Path (Get-Location).Path 'request.json')))
if ($q.workingDirectory) { Set-Location -LiteralPath $q.workingDirectory }
foreach ($pair in $q.environment.PSObject.Properties) {
    [Environment]::SetEnvironmentVariable($pair.Name,[string]$pair.Value,'Process')
}
if ($q.command) {
    $values = $q.args
    & $q.command @values
    exit $LASTEXITCODE
} else { & ([scriptblock]::Create($q.script)) }
'@
$info = New-Object Diagnostics.ProcessStartInfo
$info.FileName = Join-Path $PSHOME 'powershell.exe'
$info.Arguments = '-NoProfile -NonInteractive -EncodedCommand ' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($bootstrap))
$info.WorkingDirectory = $dir
$info.UseShellExecute = $false
$info.CreateNoWindow = $true
$info.RedirectStandardOutput = $true
$info.RedirectStandardError = $true
$p = [Diagnostics.Process]::Start($info)
$limit = 1048576
$end = [DateTime]::UtcNow.AddSeconds($q.timeoutSeconds)
$timedOut = $false
$channels = foreach ($stream in @($p.StandardOutput.BaseStream,$p.StandardError.BaseStream)) {
    $buf = New-Object byte[] 32768
    @{ data=[IO.MemoryStream]::new(); stream=$stream; buf=$buf; read=$stream.ReadAsync($buf,0,$buf.Length); truncated=$false }
}
try {
    while (!$p.HasExited -or $channels[0].read -or $channels[1].read) {
        if ([DateTime]::UtcNow -gt $end -or [IO.File]::Exists("$dir\cancel")) {
            $timedOut = $true
            if (!$p.HasExited) { & "$env:SystemRoot\System32\taskkill.exe" /PID $p.Id /T /F | Out-Null }
            break
        }
        $active = $false
        foreach ($channel in $channels) {
            if (!$channel.read -or !$channel.read.IsCompleted) { continue }
            $n = $channel.read.Result
            if (!$n) { $channel.read = $null; continue }
            $active = $true
            $take = [Math]::Min([int]($limit - $channel.data.Length),[int]$n)
            if ($n -gt $take) { $channel.truncated = $true }
            $channel.data.Write($channel.buf,0,$take)
            $channel.read = $channel.stream.ReadAsync($channel.buf,0,$channel.buf.Length)
        }
        if (!$active) { Start-Sleep -Milliseconds 15 }
    }
    if (!$p.WaitForExit(1000)) { $p.Kill() }
    $response = @{
        pid=$p.Id; user=[Security.Principal.WindowsIdentity]::GetCurrent().Name
        sessionId=[Diagnostics.Process]::GetCurrentProcess().SessionId; exitCode=$p.ExitCode
        stdout=[Text.Encoding]::UTF8.GetString($channels[0].data.ToArray()); stdoutTruncated=$channels[0].truncated
        stderr=[Text.Encoding]::UTF8.GetString($channels[1].data.ToArray()); stderrTruncated=$channels[1].truncated
        build=[Environment]::OSVersion.Version.Build; timedOut=$timedOut
    }
    [IO.File]::WriteAllText("$dir\output",(ConvertTo-Json $response -Compress))
    [IO.File]::Move("$dir\output","$dir\done")
} finally { if (!$p.HasExited) { $p.Kill() }; $p.Dispose() }
