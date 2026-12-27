# Fake claude for side questions (SideAskTests): one process, many turns, stream-json in and out with --replay-user-messages.
# The first message starts with the app's system-reminder; it is stripped to read the command (first word):
#   say <text>        answer <text> in two pieces
#   wait <file>       write 'half', then hold the answer until <file> exists (then ' done')
#   pid               answer our process id
#   prompt            answer the whole message as it came
#   use <n>           answer 'used', with <n> output tokens in the result usage
#   ask <tool> <key> <value>   ask the app for permission with input {key: value}; answer 'allow' or 'deny: <message>'
#   die               write to stderr and exit 3 in the middle of the turn
# Controls: interrupt (ends the running turn with error_during_execution).
# ASCII only - Windows PowerShell reads this file as ANSI.
[Console]::OutputEncoding = [Text.Encoding]::UTF8

function Emit([string]$line) { [Console]::Out.WriteLine($line); [Console]::Out.Flush() }
function J([string]$s) { ConvertTo-Json $s -Compress }
function Delta([string]$text) { Emit ('{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":' + (J $text) + '}}}') }
function Done([string]$text, [int]$out = 0) {
    $script:gate = $null
    $script:asked = $false
    Emit ('{"type":"result","subtype":"success","is_error":false,"result":' + (J $text) + ',"usage":{"input_tokens":0,"output_tokens":' + $out + '},"permission_denials":[]}')
}

$gate = $null; $asked = $false
# [Console]::In.ReadLineAsync() blocks in Windows PowerShell - read the raw stream so 'wait' can end
$stdin = New-Object IO.StreamReader([Console]::OpenStandardInput(), (New-Object Text.UTF8Encoding $false))
$read = $stdin.ReadLineAsync()
while ($true) {
    if ($null -ne $gate -and (Test-Path -LiteralPath $gate)) { Delta ' done'; Done 'half done' }
    if (-not $read.Wait(20)) { continue }
    $line = $read.Result
    if ($null -eq $line) { break }
    $read = $stdin.ReadLineAsync()
    if (-not $line.Trim()) { continue }
    $msg = $line | ConvertFrom-Json
    if ($msg.type -eq 'control_response' -and $asked) {
        $answer = $msg.response.response
        Done $(if ($answer.behavior -eq 'allow') { 'allow ' + (ConvertTo-Json $answer.updatedInput -Compress) } else { 'deny: ' + $answer.message })
        continue
    }
    if ($msg.type -eq 'control_request') {
        Emit ('{"type":"control_response","response":{"subtype":"success","request_id":' + (J $msg.request_id) + ',"response":{}}}')
        if ($msg.request.subtype -eq 'interrupt') {
            $gate = $null
            Emit '{"type":"result","subtype":"error_during_execution","is_error":true,"usage":{"input_tokens":0,"output_tokens":0},"permission_denials":[]}'
        }
        continue
    }
    if ($msg.type -ne 'user') { continue }
    Emit '{"type":"system","subtype":"init","session_id":"side","claude_code_version":"0.0.0-fake","mcp_servers":[]}'
    $prompt = [string]$msg.message.content
    Emit ('{"type":"user","message":{"role":"user","content":' + (J $prompt) + '},"parent_tool_use_id":null,"uuid":' + (J $msg.uuid) + ',"isReplay":true}')
    $body = [regex]::Replace($prompt, '(?s)^(?:<system-reminder>.*?</system-reminder>\s*)+', '').Trim()
    $words = $body -split '\s+'
    switch ($words[0]) {
        'say' {
            $text = $body.Substring(3).Trim()
            Emit '{"type":"stream_event","event":{"type":"content_block_start","content_block":{"type":"text","text":""}}}'
            Delta $text.Substring(0, 1); Delta $text.Substring(1)
            Done $text
        }
        'wait' { Delta 'half'; $gate = $words[1] }
        'pid' { Done ([string]$PID) }
        'prompt' { Done $prompt }
        'use' { Done 'used' ([int]$words[1]) }
        'ask' {
            $asked = $true
            Emit ('{"type":"control_request","request_id":"req_s","request":{"subtype":"can_use_tool","tool_name":' + (J $words[1]) + ',"input":{' + (J $words[2]) + ':' + (J $words[3]) + '},"tool_use_id":"toolu_s"}}')
        }
        'die' { [Console]::Error.WriteLine('fake died'); exit 3 }
        default { Done ('echo ' + $body) }
    }
}
