namespace ExHyperV.Mcp.Vm;

// Fixed PowerShell Direct commands. All per-request values are data on standard input.
internal static class GuestCommands
{
    internal const string Direct = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        function New-GuestCredential($value) {
            $secret = New-Object Security.SecureString
            foreach ($ch in $value.password.ToCharArray()) { $secret.AppendChar($ch) }
            $secret.MakeReadOnly()
            return [pscredential]::new($value.userName, $secret)
        }
        function Send-Result($value) {
            $text = ConvertTo-Json -Compress -Depth 12 -InputObject $value
            [Console]::WriteLine([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($text)))
        }
        try {
            $inputStream = [IO.StreamReader]::new([Console]::OpenStandardInput(),[Text.Encoding]::UTF8)
            $request = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($inputStream.ReadLine())))
            $credential = New-GuestCredential $request.credential
            $connection = @{VMId=[guid]$request.vm; Credential=$credential}
            $worker = [scriptblock]::Create($request.worker)
            $parameters = @($request.id, ($request.payload | ConvertTo-Json -Compress -Depth 12), $request.runner)
            $cancel = {
                param($id)
                $dir = Join-Path $env:ProgramData "ExHyperV-$id"
                if (Test-Path -LiteralPath $dir) { [IO.File]::WriteAllText("$dir\cancel",'') }
            }
            if ($request.via) {
                $connection = @{VMId=[guid]$request.via; Credential=(New-GuestCredential $request.viaCredential)}
                $nested = {
                    param($vm,$auth,$code,$values)
                    $ErrorActionPreference = 'Stop'
                    $reply = Invoke-Command -VMId $vm -Credential $auth -ScriptBlock ([scriptblock]::Create($code)) -ArgumentList $values
                    if ($null -ne $reply) { return $reply.ToString() }
                }
                $parameters = @([guid]$request.vm, $credential, $worker.ToString(), $parameters)
                $worker = $nested
            }
            if ($request.payload.transfer) {
                $outer = New-PSSession @connection
                try {
                    if ($request.via) {
                        Invoke-Command -Session $outer -ScriptBlock {
                            param($vm,$auth)
                            $ErrorActionPreference = 'Stop'
                            $global:innerSession = New-PSSession -VMId $vm -Credential $auth
                        } -ArgumentList @([guid]$request.vm,$credential)
                    }
                    while ($line = $inputStream.ReadLine()) {
                        if ($line -eq 'done') { break }
                        if ($request.via) {
                            $reply = Invoke-Command -Session $outer -ScriptBlock {
                                param($code,$data)
                                $ErrorActionPreference = 'Stop'
                                $result = Invoke-Command -Session $global:innerSession -ScriptBlock ([scriptblock]::Create($code)) -ArgumentList $data
                                return $result.ToString()
                            } -ArgumentList @($request.worker,$line)
                        } else {
                            $reply = Invoke-Command -Session $outer -ScriptBlock $worker -ArgumentList $line
                        }
                        [Console]::WriteLine([string]$reply)
                    }
                    Send-Result @{complete=$true}
                } finally { Remove-PSSession $outer }
                exit 0
            }
            $job = Invoke-Command @connection -ScriptBlock $worker -ArgumentList $parameters -AsJob
            try {
                $stop = $inputStream.ReadLineAsync()
                while ($job.State -in 'Running','NotStarted') {
                    if ($stop.IsCompleted) {
                        if ($request.via) {
                            Invoke-Command @connection -ScriptBlock $nested -ArgumentList @([guid]$request.vm,$credential,$cancel.ToString(),@($request.id))
                        } else {
                            Invoke-Command @connection -ScriptBlock $cancel -ArgumentList $request.id
                        }
                        $null = Wait-Job $job -Timeout 6
                        if ($job.State -ne 'Completed') { exit 2 }
                        break
                    }
                    Start-Sleep -Milliseconds 75
                }
                $data = Receive-Job $job
                if ($job.State -ne 'Completed') { exit 1 }
                Send-Result (ConvertFrom-Json -InputObject ([string]$data))
            } finally { Remove-Job $job -Force -ErrorAction SilentlyContinue }
        } catch { exit 1 }
        """;

    internal const string Execute = """
        param($id,$payload,$runner)
        $ErrorActionPreference = 'Stop'
        $q = ConvertFrom-Json $payload
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        $interactive = $q.session -eq 'interactive'
        if ($interactive) {
            $desktop = @(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | Where-Object {
                $_.SessionId -gt 0 -and (Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid).Sid -eq $identity.User.Value
            } | Select-Object -ExpandProperty SessionId -Unique)
            if ($desktop.Count -ne 1) { return '{"noSession":true}' }
        }
        $dir = Join-Path $env:ProgramData "ExHyperV-$id"
        if (Test-Path -LiteralPath $dir) { throw 'Conflict' }
        $acl = New-Object Security.AccessControl.DirectorySecurity
        $acl.SetAccessRuleProtection($true,$false)
        foreach ($sid in @($identity.User,[Security.Principal.SecurityIdentifier]::new('S-1-5-18'))) {
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
        }
        $null = [IO.Directory]::CreateDirectory($dir,$acl)
        $task = "ExHyperV-$id"
        $registered = $false
        try {
            [IO.File]::WriteAllText("$dir\request.json",$payload)
            $code = "Set-Location -LiteralPath '" + $dir.Replace("'","''") + "'" + [Environment]::NewLine + $runner
            $arguments = '-NoProfile -NonInteractive -EncodedCommand ' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($code))
            $exe = Join-Path $PSHOME 'powershell.exe'
            if ($interactive) {
                $principal = New-ScheduledTaskPrincipal -UserId $identity.Name -LogonType Interactive -RunLevel Highest
                $action = New-ScheduledTaskAction -Execute $exe -Argument $arguments -WorkingDirectory $dir
                $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
                $null = Register-ScheduledTask -TaskName $task -Action $action -Principal $principal -Settings $settings
                $registered = $true
                Start-ScheduledTask -TaskName $task
            } else {
                $worker = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru
            }
            $until = [DateTime]::UtcNow.AddSeconds($q.timeoutSeconds + 5)
            while (!(Test-Path -LiteralPath "$dir\done")) {
                if ([DateTime]::UtcNow -gt $until -or (!$interactive -and $worker.HasExited)) { throw 'Execution failed' }
                Start-Sleep -Milliseconds 80
            }
            return [IO.File]::ReadAllText("$dir\done")
        } finally {
            if ($registered) {
                Stop-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
                Unregister-ScheduledTask -Confirm:$false -TaskName $task -ErrorAction SilentlyContinue
            }
            if ($worker -and !$worker.WaitForExit(1500)) { $worker.Kill() }
            Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
        }
        """;

    internal const string Files = """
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
                if ($q.overwrite -and [IO.File]::Exists($path)) { [IO.File]::Replace($temp,$path,[NullString]::Value) }
                else { [IO.File]::Move($temp,$path) }
            }
            'discard' { [IO.File]::Delete($path) }
            default { throw 'Invalid operation' }
        }
        [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes((ConvertTo-Json $result -Depth 5 -Compress)))
        """;

    internal const string Runner = """
        $ErrorActionPreference = 'Stop'
        $dir = (Get-Location).Path
        $q = ConvertFrom-Json ([IO.File]::ReadAllText("$dir\request.json"))
        $bootstrap = @'
        $ProgressPreference = 'SilentlyContinue'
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
        $info.Arguments = '-NoProfile -NonInteractive -OutputFormat Text -EncodedCommand ' + [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($bootstrap))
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
        """;

    internal const string Status = """
        $ErrorActionPreference = 'Stop'
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        $users = @(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | Where-Object SessionId -gt 0 | ForEach-Object {
            $owner = Invoke-CimMethod -InputObject $_ -MethodName GetOwner
            $sid = (Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid).Sid
            @{user=($owner.Domain + '\' + $owner.User); sessionId=$_.SessionId; current=($sid -eq $identity.User.Value)}
        })
        $processes = @(Get-Process -Name LogonUI,msoobe,CloudExperienceHostBroker,TiWorker,TrustedInstaller,MoUsoCoreWorker,wuauclt -ErrorAction SilentlyContinue)
        $setup = Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\Setup'
        $matching = @($users | Where-Object current)
        $locked = @($processes | Where-Object { $_.Name -eq 'LogonUI' -and (!$matching -or $_.SessionId -in $matching.sessionId) }).Count -gt 0
        $oobe = $setup.OOBEInProgress -eq 1 -or $setup.SystemSetupInProgress -eq 1 -or 'msoobe' -in $processes.Name -or
            @($users | Where-Object { $_.user -like '*\defaultuser0' }).Count -gt 0
        $pending = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or
            (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') -or
            $null -ne (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue)
        @{
            users=$users; locked=$locked; oobe=$oobe; pendingReboot=$pending
            desktopReady=($matching.Count -eq 1 -and !$locked -and !$oobe)
            updateProcesses=@($processes | Where-Object Name -in TiWorker,TrustedInstaller,MoUsoCoreWorker,wuauclt | Select-Object -ExpandProperty Name)
            build=[Environment]::OSVersion.Version.Build
        } | ConvertTo-Json -Depth 4 -Compress
        """;
}
