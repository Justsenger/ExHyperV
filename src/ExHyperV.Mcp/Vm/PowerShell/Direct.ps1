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
            Invoke-Command -VMId $vm -Credential $auth -ScriptBlock ([scriptblock]::Create($code)) -ArgumentList $values
        }
        $parameters = @([guid]$request.vm, $credential, $worker.ToString(), $parameters)
        $worker = $nested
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
                exit 2
            }
            Start-Sleep -Milliseconds 75
        }
        $data = Receive-Job $job
        if ($job.State -ne 'Completed') { exit 1 }
        Send-Result (ConvertFrom-Json -InputObject ([string]$data))
    } finally { Remove-Job $job -Force -ErrorAction SilentlyContinue }
} catch { exit 1 }
