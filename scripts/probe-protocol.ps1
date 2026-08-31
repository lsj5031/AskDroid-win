# Verifies the droid stream-jsonrpc protocol on Windows, mirroring what
# Services/DroidEngine.cs sends and the original's scripts/probe-protocol.sh.
#
#   .\scripts\probe-protocol.ps1                        # handshake only
#   .\scripts\probe-protocol.ps1 -Prompt "say OK"       # full turn
#   .\scripts\probe-protocol.ps1 -WithImage             # full turn + attached PNG
param(
    [string]$Prompt = "",
    [switch]$WithImage
)

$ErrorActionPreference = 'Stop'
$droid = (Get-Command droid -ErrorAction Stop).Source
$workingDirectory = Join-Path $env:TEMP "askdroid-probe"
New-Item -ItemType Directory -Force $workingDirectory | Out-Null

$psi = [System.Diagnostics.ProcessStartInfo]::new()
$psi.FileName = $droid
$psi.Arguments = 'exec --input-format stream-jsonrpc --output-format stream-jsonrpc'
$psi.UseShellExecute = $false
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.CreateNoWindow = $true
$psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
$psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
$psi.StandardInputEncoding = [System.Text.Encoding]::UTF8
$psi.WorkingDirectory = $workingDirectory

$proc = [System.Diagnostics.Process]::Start($psi)

function Send([object]$obj) {
    $proc.StandardInput.WriteLine(($obj | ConvertTo-Json -Compress -Depth 12))
    $proc.StandardInput.Flush()
}

function ReadLine([int]$timeoutMs) {
    $task = $proc.StandardOutput.ReadLineAsync()
    if (-not $task.Wait($timeoutMs)) { throw "Timed out waiting for a JSON-RPC line." }
    return $task.Result
}

function RespondTo([string]$id, [object]$result) {
    Send ([ordered]@{
        jsonrpc = '2.0'; factoryApiVersion = '1.0.0'; factoryProtocolVersion = '1.1.0'
        type = 'response'; id = $id; result = $result
    })
}

# 1. initialize_session
Send ([ordered]@{
    jsonrpc = '2.0'; factoryApiVersion = '1.0.0'; factoryProtocolVersion = '1.1.0'
    type = 'request'; id = '1'; method = 'droid.initialize_session'
    params = @{ machineId = 'askdroid-probe'; cwd = $workingDirectory; autoRejectPermissionRequests = $true }
})

$deadline = [DateTime]::UtcNow.AddSeconds(25)
$initResult = $null
while ($null -eq $initResult) {
    $remaining = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds
    if ($remaining -le 0) { throw "initialize_session did not respond in 25s" }
    $line = ReadLine $remaining
    if (-not $line) { throw "stdout closed before initialize responded" }
    $message = $line | ConvertFrom-Json
    if ("$($message.id)" -eq '1') { $initResult = $message.result }
}
$summary = ($initResult | ConvertTo-Json -Compress -Depth 5)
Write-Output ("initialize_session ok: " + $summary.Substring(0, [Math]::Min(200, $summary.Length)) + "...")

if ([string]::IsNullOrWhiteSpace($Prompt)) {
    Send ([ordered]@{
        jsonrpc = '2.0'; factoryApiVersion = '1.0.0'; factoryProtocolVersion = '1.1.0'
        type = 'request'; id = 'close'; method = 'droid.close_session'
        params = @{ reason = 'other' }
    })
    $proc.StandardInput.Close()
    if (-not $proc.WaitForExit(5000)) { $proc.Kill() }
    Write-Output "handshake ok"
    exit 0
}

# 2. add_user_message (optionally with an image, like the HUD's attach flow)
$parameters = [ordered]@{ text = $Prompt }
if ($WithImage) {
    $imagePath = Join-Path $PSScriptRoot 'probe-image.png'
    $parameters.images = @(@{
        type = 'base64'
        data = [Convert]::ToBase64String([IO.File]::ReadAllBytes($imagePath))
        mediaType = 'image/png'
    })
}

Send ([ordered]@{
    jsonrpc = '2.0'; factoryApiVersion = '1.0.0'; factoryProtocolVersion = '1.1.0'
    type = 'request'; id = '2'; method = 'droid.add_user_message'
    params = $parameters
})

# 3. Consume notifications until agent_turn_completed.
$answer = New-Object System.Text.StringBuilder
$eventCounts = @{}
$deadline = [DateTime]::UtcNow.AddSeconds(240)
$done = $false
while (-not $done) {
    $remaining = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds
    if ($remaining -le 0) { throw "turn did not complete in 240s" }
    $line = ReadLine $remaining
    if (-not $line) { break }

    $message = $line | ConvertFrom-Json

    # Requests from droid: auto-decline, exactly like the engine does.
    if ($message.method -eq 'droid.request_permission') {
        RespondTo "$($message.id)" @{ selectedOption = 'cancel' }
        continue
    }
    if ($message.method -eq 'droid.ask_user') {
        RespondTo "$($message.id)" @{ cancelled = $true; answers = @() }
        continue
    }

    $payload = $message.params
    if ($payload -and $payload.notification) { $payload = $payload.notification }
    elseif ($payload -and $payload.event) { $payload = $payload.event }
    if (-not $payload) { $payload = $message }

    $kind = if ($payload.type) { "$($payload.type)" } else { "$($message.method)" }
    $eventCounts[$kind] = 1 + ($eventCounts[$kind] ?? 0)

    switch ("$($payload.type)") {
        'assistant_text_delta' { [void]$answer.Append([string]$payload.textDelta) }
        'assistant_message' { [void]$answer.Append([string]$payload.text) }
        'agent_turn_completed' {
            $done = $true
            Write-Output ("turn_completed: durationMs=" + $payload.durationMs +
                " tokens=" + ($payload.tokenUsage | ConvertTo-Json -Compress))
        }
        'error' { Write-Output "error event: $($payload.message)"; $done = $true }
    }
}

Send ([ordered]@{
    jsonrpc = '2.0'; factoryApiVersion = '1.0.0'; factoryProtocolVersion = '1.1.0'
    type = 'request'; id = 'close'; method = 'droid.close_session'
    params = @{ reason = 'other' }
})
$proc.StandardInput.Close()
if (-not $proc.WaitForExit(5000)) { $proc.Kill() }

$stderr = $proc.StandardError.ReadToEnd()
if ($stderr.Trim()) { Write-Output "stderr: $($stderr.Trim())" }

Write-Output ("events: " + (($eventCounts.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }) -join ' '))
Write-Output ("answer: " + $answer.ToString())
