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
