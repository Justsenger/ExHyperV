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
$oobe = $setup.OOBEInProgress -eq 1 -or $setup.SystemSetupInProgress -eq 1 -or 'msoobe' -in $processes.Name
$pending = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or
    (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') -or
    $null -ne (Get-ItemProperty -LiteralPath 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager' -Name PendingFileRenameOperations -ErrorAction SilentlyContinue)
@{
    users=$users; locked=$locked; oobe=$oobe; pendingReboot=$pending
    desktopReady=($matching.Count -eq 1 -and !$locked -and !$oobe)
    updateProcesses=@($processes | Where-Object Name -in TiWorker,TrustedInstaller,MoUsoCoreWorker,wuauclt | Select-Object -ExpandProperty Name)
    build=[Environment]::OSVersion.Version.Build
} | ConvertTo-Json -Depth 4 -Compress
