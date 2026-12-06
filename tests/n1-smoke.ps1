# N1 local two-process smoke test: a host process and a separate client process (TS2MP.NetSmoke.exe, the real
# SessionNode + join-code handshake over UDP on 127.0.0.1) each get the code through their process environment,
# exactly like the launcher passes it to the game. Also checks that a second client with a wrong code is refused.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $repo 'build\tests\TS2MP.NetSmoke.exe'
$root = Join-Path $env:TEMP ("ts2mp-n1-smoke-" + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Force $root | Out-Null
$script:fail = 0; $script:pass = 0
function Check($name, $cond) { if ($cond) { $script:pass++; Write-Host "PASS  $name" } else { $script:fail++; Write-Host "FAIL  $name" } }
function StartWithCode($code, [string[]]$a, $tag) {
    $psi = New-Object Diagnostics.ProcessStartInfo($exe, ($a -join ' '))
    $psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $psi.CreateNoWindow = $true
    $psi.EnvironmentVariables['TS2MP_JOIN_CODE'] = $code
    return [Diagnostics.Process]::Start($psi)
}

$code = (& $exe newcode).Trim()
$port = 37800
$h = StartWithCode $code @('host', '127.0.0.1', "$port", "`"$root`"") 'host'
Start-Sleep -Milliseconds 500
$c = StartWithCode $code @('client', '127.0.0.1', "$port", "`"$root`"") 'client'
$c.WaitForExit(25000) | Out-Null; $h.WaitForExit(25000) | Out-Null
$co = $c.StandardOutput.ReadToEnd(); $ho = $h.StandardOutput.ReadToEnd()
Write-Host "   host  : $($ho.Trim())"; Write-Host "   client: $($co.Trim())"
Check 'host process + client process: join-code handshake, message both ways, clean exit' ($h.ExitCode -eq 0 -and $c.ExitCode -eq 0 -and $co -match 'SMOKE_OK' -and $ho -match 'SMOKE_OK host authenticated 1')

$port = 37801
$h = StartWithCode $code @('host', '127.0.0.1', "$port", "`"$root\b`"") 'host'
Start-Sleep -Milliseconds 500
$wrong = (& $exe newcode).Trim()
$c = StartWithCode $wrong @('client', '127.0.0.1', "$port", "`"$root\b`"") 'client'
$c.WaitForExit(25000) | Out-Null
$co = $c.StandardOutput.ReadToEnd()
Write-Host "   client (wrong code): $($co.Trim())"
Check 'client process with a wrong code is refused (AuthFailed, no retry)' ($c.ExitCode -eq 5 -and $co -match 'AuthFailed')
if (-not $h.HasExited) { $h.Kill() }

# W7.2.1: the listen / connect diagnostics of the two processes above, and a client process started BEFORE the host process
# (no reply at first, joins once the host listens) on the any-address bind the F8 host uses.
$hl = Get-Content (Join-Path $root 'host.log') -Raw; $cl = Get-Content (Join-Path $root 'client.log') -Raw
Check 'W7.2.1 host log: HOST_SOCKET_BOUND -> HOST_RECEIVE_LOOP_STARTED -> HOST_LISTENING, HOST_CONNECT_REQUEST, HOST_SESSION_STOPPED socketReleased=True' ($hl -match 'HOST_SOCKET_BOUND' -and $hl -match 'HOST_RECEIVE_LOOP_STARTED' -and $hl -match 'HOST_LISTENING' -and $hl -match 'HOST_CONNECT_REQUEST #1' -and $hl -match 'HOST_SESSION_STOPPED.*socketReleased=True')
Check 'W7.2.1 client log: TRANSPORT_CONNECTED, no CONNECT_NO_RESPONSE' ($cl -match 'TRANSPORT_CONNECTED' -and $cl -notmatch 'CONNECT_NO_RESPONSE')
$port = 37802
$c = StartWithCode $code @('client', '127.0.0.1', "$port", "`"$root\late`"") 'client'
Start-Sleep -Milliseconds 4000
$h = StartWithCode $code @('host', '0.0.0.0', "$port", "`"$root\late`"") 'host'
$c.WaitForExit(25000) | Out-Null; $h.WaitForExit(25000) | Out-Null
$co = $c.StandardOutput.ReadToEnd(); $ho = $h.StandardOutput.ReadToEnd()
Write-Host "   late host : $($ho.Trim())"; Write-Host "   early client: $($co.Trim())"
$cl = Get-Content (Join-Path $root 'late\client.log') -Raw
Check 'W7.2.1 client process started before the host process (0.0.0.0 bind): CONNECT_NO_RESPONSE first, then joins' ($c.ExitCode -eq 0 -and $h.ExitCode -eq 0 -and $cl -match 'CONNECT_NO_RESPONSE' -and $cl -match 'HANDSHAKE_OK client side')
$logs = (Get-ChildItem $root -Recurse -Filter *.log | ForEach-Object { Get-Content $_.FullName -Raw }) -join "`n"
Check 'neither process wrote a join code to its log' ($logs -notmatch [regex]::Escape($code) -and $logs -notmatch $code.Replace('-', '') -and $logs -notmatch $wrong.Replace('-', ''))
Write-Host "RESULT: $script:pass passed, $script:fail failed (logs: $root)"
if ($script:fail) { exit 1 } else { exit 0 }
