# tools\discord-notify.ps1 against a local stand-in for Discord and GitHub (HttpListener on 127.0.0.1). No internet, no secrets, no real message.
# Runs in Windows PowerShell 5.1 and PowerShell 7. Keep this file ASCII.
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot; $script:pass = 0; $script:fail = 0
function Check($n, $ok) { if ($ok) { $script:pass++; Write-Host "PASS  $n" } else { $script:fail++; Write-Host "FAIL  $n" } }
foreach ($n in 'DISCORD_WEBHOOK', 'GITHUB_TOKEN', 'GITHUB_ACTIONS', 'GITHUB_STEP_SUMMARY', 'GITHUB_REPOSITORY', 'GITHUB_API_URL', 'GITHUB_EVENT_NAME', 'DISCORD_RELEASE_ROLE_ID', 'NOTIFY_TITLE', 'NOTIFY_MESSAGE') { [Environment]::SetEnvironmentVariable($n, $null) }

# ---- stand-in server: takes the next scripted answer, otherwise 200
$port = 0; $listener = $null
foreach ($try in 1..20) {
    $port = Get-Random -Minimum 20000 -Maximum 60000; $listener = New-Object Net.HttpListener; $listener.Prefixes.Add("http://127.0.0.1:$port/")
    try { $listener.Start(); break } catch { $listener = $null }
}
if (-not $listener) { throw 'no free port' }
$answers = [Collections.Queue]::Synchronized((New-Object Collections.Queue)); $seen = [Collections.ArrayList]::Synchronized((New-Object Collections.ArrayList))
$ps = [PowerShell]::Create().AddScript({
    param($listener, $answers, $seen)
    while ($listener.IsListening) {
        try { $c = $listener.GetContext() } catch { break }
        $r = New-Object IO.StreamReader ($c.Request.InputStream, [Text.Encoding]::UTF8)
        [void]$seen.Add(@{ Method = $c.Request.HttpMethod; Url = $c.Request.RawUrl; Body = $r.ReadToEnd(); Auth = $c.Request.Headers['Authorization'] })
        $a = if ($answers.Count) { $answers.Dequeue() } else { @{ Status = 200; Body = '{"id":"1"}' } }
        if ($a.Status -eq 0) { $c.Response.Abort(); continue }
        $c.Response.StatusCode = $a.Status
        if ($a.Headers) { foreach ($k in $a.Headers.Keys) { $c.Response.AddHeader($k, $a.Headers[$k]) } }
        $b = [Text.Encoding]::UTF8.GetBytes([string]$a.Body); $c.Response.OutputStream.Write($b, 0, $b.Length); $c.Response.Close()
    }
}).AddArgument($listener).AddArgument($answers).AddArgument($seen)
[void]$ps.BeginInvoke()

$token = 'SECRET-token_0123456789'; $hook = "http://127.0.0.1:$port/api/webhooks/42/$token"
. "$repo\tools\discord-notify.ps1"
$realPattern = $WebhookPattern
$WebhookPattern = '^http://127\.0\.0\.1:\d+/api/webhooks/\d+/[\w-]+$'; $GitHubApi = "http://127.0.0.1:$port"
$script:waits = @(); function Wait-Seconds([double]$Seconds) { $script:waits += $Seconds }

# Runs one notification; Out = everything printed, Error = the message the user would see
$script:printed = ''   # everything any run printed or reported, for the secret check at the end
function Run($channel, $mode, $scripted, $tag = 'v1.0.0') {
    $answers.Clear(); $seen.Clear(); $script:waits = @(); $err = ''
    foreach ($a in $scripted) { $answers.Enqueue($a) }
    $out = & { try { Invoke-Notification $channel $mode $tag } catch { $script:caught = Protect-Text $_.Exception.Message } } *>&1 | Out-String
    if ($script:caught) { $err = $script:caught; $script:caught = $null }
    $script:printed += $out + $err
    return @{ Out = $out; Error = $err; Seen = @($seen.ToArray()); Posts = @($seen.ToArray() | Where-Object { $_.Method -eq 'POST' }); Waits = $script:waits }
}
function Release($body, $pre = $false, $tag = 'v1.0.0', $assets = @()) {
    return New-Object PSObject -Property @{ tag_name = $tag; prerelease = $pre; body = $body; html_url = "https://github.com/x/y/releases/tag/$tag"; published_at = '2026-12-26T04:03:14Z'; assets = $assets }
}
function Answer($release) { return @{ Status = 200; Body = ($release | ConvertTo-Json -Depth 8) } }
function Total($m) {
    $e = $m.embeds[0]; $n = $e.title.Length + $e.description.Length + $e.footer.text.Length + $e.author.name.Length
    foreach ($f in $e.fields) { if ($f) { $n += $f.name.Length + $f.value.Length } }; return $n
}
function Squash($s) { return ($s -replace '\s', '') }

$zip = New-Object PSObject -Property @{ name = 'StolenPlayer-v1.0.0.zip'; size = 1545324; state = 'uploaded'; browser_download_url = 'https://github.com/x/y/releases/download/v1.0.0/StolenPlayer-v1.0.0.zip' }
$sha = New-Object PSObject -Property @{ name = 'StolenPlayer-v1.0.0.sha256'; size = 94; state = 'uploaded'; browser_download_url = 'https://github.com/x/y/releases/download/v1.0.0/StolenPlayer-v1.0.0.sha256' }
$uml = [string][char]0xFC; $emoji = [char]::ConvertFromUtf32(0x1F697)
$notes = "## Big update`r`n`r`nShared cars for$uml both $emoji players.`r`n`r`n### New`r`n- **One:** first`r`n- Two`r`n  - nested`r`n- Three`r`n- Four`r`n- Five`r`n- Six`r`n`r`n#### Small print`r`nHello @everyone <@&123>"

try {
    # ---- content
    $m = @(New-ReleaseMessages 'announcements' (Release $notes)); $e = $m[0].embeds[0]
    Check 'announcement: one embed with version, summary and release link' ($m.Count -eq 1 -and $e.title -eq 'StolenPlayer v1.0.0 is available (public alpha)' -and $e.url -like '*/v1.0.0' -and $e.description.Contains("Shared cars for$uml both $emoji players.") -and $e.description.Contains('- **One:** first') -and $e.description.Contains('](https://github.com/x/y/releases/tag/v1.0.0)') -and $e.fields[0].value -eq 'v1.0.0')
    Check 'announcement: at most five highlights, no nested points' ($e.description.Contains('- Five') -and -not $e.description.Contains('- Six') -and -not $e.description.Contains('nested'))
    $s = Get-ReleaseSummary "## Fixes`n- A`n- B`n`n## Installation`nExtract the ZIP."
    Check 'summary: installation text after the list is not used' ($s.Intro -eq '' -and ($s.Items -join ',') -eq 'A,B')
    $s = Get-ReleaseSummary 'Only one sentence.'
    Check 'summary: a single sentence is enough' ($s.Intro -eq 'Only one sentence.' -and $s.Items.Count -eq 0)
    $m = @(New-ReleaseMessages 'announcements' (Release $null)) + @(New-ReleaseMessages 'changelog' (Release ''))
    Check 'empty release notes give a neutral text' ($m[0].embeds[0].description -like 'A new version*' -and $m[1].embeds[0].description -like 'No release notes*')

    $bad = 0; foreach ($c in 'announcements', 'changelog', 'downloads') {
        $a = @(New-ReleaseMessages $c (Release $notes))[0].embeds[0]; $b = @(New-ReleaseMessages $c (Release $notes $true))[0].embeds[0]; $t = @(New-ReleaseMessages $c (Release $notes $false 'v2.0.0-alpha.1'))[0].embeds[0]
        if ($a.title -like 'Pre-release*' -or $a.color -eq $b.color -or $b.title -notlike 'Pre-release: *' -or -not $b.description.StartsWith('**This is a pre-release') -or $t.title -notlike 'Pre-release: *') { $bad++ }
    }
    Check 'pre-releases differ in title, colour and warning in all three channels, by flag or by tag' ($bad -eq 0)

    $bad = 0; $configured = $Maturity
    foreach ($x in @(@('alpha', 'Public alpha', 'Pre-release (public alpha)'), @('beta', 'Public beta', 'Pre-release (public beta)'), @('stable', 'Stable release', 'Pre-release'))) {
        $Maturity = $x[0]
        foreach ($c in 'announcements', 'changelog', 'downloads') {
            $a = @(New-ReleaseMessages $c (Release $notes))[0]; $b = @(New-ReleaseMessages $c (Release $notes $true))[0]
            if ($x[0] -ne 'stable' -and (($a, $b | ConvertTo-Json -Depth 9) -match 'stable' -or $a.embeds[0].title -notmatch "\(public $($x[0])\)")) { $bad++ }
            if ($x[0] -eq 'stable' -and $a.embeds[0].title -match 'public') { $bad++ }
            if ($c -ne 'changelog' -and ($a.embeds[0].fields[1].value -cne $x[1] -or $b.embeds[0].fields[1].value -cne $x[2])) { $bad++ }
        }
    }
    $Maturity = 'gold'; try { [void]@(New-ReleaseMessages 'changelog' (Release $notes)); $bad++ } catch { }
    $Maturity = $configured
    Check 'maturity: alpha, beta and stable are labelled as configured, alpha is never called stable, a typo is refused' ($bad -eq 0 -and $configured -eq 'alpha')

    $e = @(New-ReleaseMessages 'downloads' (Release $notes $false 'v1.0.0' @($sha, $zip)))[0].embeds[0]
    Check 'downloads: ZIP first, sizes, Nexus and release link' ($e.description.IndexOf('v1.0.0.zip]') -lt $e.description.IndexOf('.sha256]') -and $e.description.Contains('(1.5 MB)') -and $e.description.Contains('(94 bytes)') -and $e.description.Contains('(https://www.nexusmods.com/thiefsimulator2/mods/10)') -and $e.description.Contains('/releases/tag/v1.0.0)'))
    $many = 1..90 | ForEach-Object { New-Object PSObject -Property @{ name = "file-$_.bin"; size = 5; state = 'uploaded'; browser_download_url = 'https://github.com/x/y/' + ('d' * 80) + $_ } }
    $x = @(New-ReleaseMessages 'downloads' (Release '' $true 'v1.0.0' $many))[0]; $none = @(New-ReleaseMessages 'downloads' (Release ''))[0]
    Check 'downloads: many files stay inside the limit, no files are reported' ($x.embeds[0].description.Length -le 4096 -and $x.embeds[0].description -match '\d+ more on the \[release page\]' -and $none.embeds[0].description.Contains('No files are attached'))

    # ---- splitting
    $long = (1..400 | ForEach-Object { if ($_ % 25 -eq 0) { "`n## Section $_`n" } else { "- Point $_ " + ('word ' * 12).Trim() } }) -join "`n"
    $m = @(New-ReleaseMessages 'changelog' (Release $long)); $joined = ($m | ForEach-Object { $_.embeds[0].description }) -join "`n"
    Check "changelog: long notes split completely ($($m.Count) messages), numbered, inside all limits" ($m.Count -gt 3 -and (Squash $joined) -ceq (Squash $long) -and $m[1].embeds[0].title.EndsWith("(2/$($m.Count))") -and -not @($m | Where-Object { $_.embeds[0].description.Length -gt 4096 -or (Total $_) -gt 6000 }))
    Check 'changelog: parts start at a section' (-not @($m | Select-Object -Skip 1 | Where-Object { -not $_.embeds[0].description.StartsWith('## Section') }))
    $code = "Intro`n" + '```csharp' + "`n" + ((1..300 | ForEach-Object { "    line $_ of the code block" }) -join "`n") + "`n" + '```' + "`nEnd"
    $p = @(Split-Markdown $code)
    Check 'code block over several parts: closed and reopened, nothing lost' ($p.Count -gt 1 -and -not @($p | Where-Object { [regex]::Matches($_, '```').Count % 2 }) -and $p[1].StartsWith('```csharp') -and [regex]::Matches(($p -join "`n"), 'line \d+ of').Count -eq 300)
    $p = @(Split-Markdown ($emoji * 5000)); $c2 = @(Split-Markdown ('```' + "`n" + ('x' * 9000) + "`n" + '```'))
    Check 'one line without spaces: split without breaking an emoji or looping' (($p -join '') -ceq ($emoji * 5000) -and -not @($p | Where-Object { $_.Length -gt 4096 }) -and [regex]::Matches(($c2 -join ''), 'x').Count -eq 9000)
    $c = Convert-Markdown ("#### Head **x**`n<!-- hidden -->![shot](https://a/b.png)`n" + '```' + "`n#### code`n" + '```')
    Check 'Markdown Discord cannot show is converted, code is not' ($c -ceq ("**Head x**`n[shot](https://a/b.png)`n" + '```' + "`n#### code`n" + '```'))
    $l = Limit-Text ('**bold ' + ('w ' * 30) + '[text](https://example.com/long)**') 75
    Check 'shortened text leaves no half link or open bold' ($l.Length -le 75 -and $l.EndsWith('...') -and $l -notmatch '\[' -and -not ([regex]::Matches($l, '\*\*').Count % 2))

    # ---- development update
    $m = @(New-DevelopmentMessages '  My   title ' 'First\nSecond in BepInEx\\notes')
    Check 'development: \n is a new line, \\n stays' ($m[0].embeds[0].title -eq 'Development update: My title' -and $m[0].embeds[0].description -ceq "First`nSecond in BepInEx\notes")
    $r = 0; foreach ($t in @(@('', 'x'), @('x', '  '), @(('t' * 201), 'x'))) { try { [void]@(New-DevelopmentMessages $t[0] $t[1]) } catch { $r++ } }
    Check 'development: empty or too long input is refused' ($r -eq 3)

    # ---- sending
    $env:DISCORD_WEBHOOK = " $hook`n"; $env:GITHUB_TOKEN = 'gh-secret'; $env:GITHUB_EVENT_NAME = 'release'
    $ok = Answer (Release $notes $false 'v1.0.0' @($zip, $sha))
    $r = Run 'announcements' 'send' @($ok); $j = $r.Posts[0].Body | ConvertFrom-Json
    Check 'send: one confirmed POST, UTF-8 intact' (-not $r.Error -and $r.Posts.Count -eq 1 -and $r.Posts[0].Url -eq "/api/webhooks/42/$token`?wait=true" -and $j.embeds[0].description.Contains("for$uml both $emoji") -and $j.username -eq 'StolenPlayer')
    Check 'send: GitHub token goes to GitHub only' ($r.Seen[0].Url -eq '/repos/wake2201/stolenplayer/releases/tags/v1.0.0' -and $r.Seen[0].Auth -eq 'Bearer gh-secret' -and -not $r.Posts[0].Auth)
    $env:NOTIFY_TITLE = 'T @here'; $env:NOTIFY_MESSAGE = 'M @everyone'; $bad = 0; $looks = @{}
    foreach ($c in 'announcements', 'changelog', 'downloads', 'development') {
        $q = Run $c 'send' $(if ($c -ne 'development') { @($ok) } else { @() })
        foreach ($p in $q.Posts) { $j = $p.Body | ConvertFrom-Json; if ($p.Body -notmatch '"allowed_mentions":\{"parse":\[\]\}' -or $j.content) { $bad++ }; $looks["$($j.username)|$($j.embeds[0].author.name)|$($j.embeds[0].footer.text)"] = 1 }
        if (-not $q.Posts.Count) { $bad++ }
    }
    Check 'every channel: all mentions disabled, same branding' ($bad -eq 0 -and $looks.Count -eq 1)

    # ---- role mention: production announcement of a normal release, nothing else
    $role = '123456789012345678'; $env:DISCORD_RELEASE_ROLE_ID = $role
    $r = Run 'announcements' 'send' @(Answer (Release "$notes <@&999999999999999999>"))
    $j = $r.Posts[0].Body | ConvertFrom-Json
    Check 'role: a real announcement may notify exactly the configured role' ($j.content -ceq "<@&$role>" -and $r.Posts[0].Body.Contains("`"allowed_mentions`":{`"parse`":[],`"roles`":[`"$role`"]}"))
    $bad = 0; $n = 0
    foreach ($x in @(@('changelog', 'send'), @('downloads', 'send'), @('development', 'send'), @('announcements', 'test'), @('changelog', 'test'), @('downloads', 'test'), @('development', 'test'), @('announcements', 'send', $true))) {
        $q = Run $x[0] $x[1] $(if ($x[0] -ne 'development') { @(Answer (Release $notes ([bool]$x[2]))) } else { @() })
        foreach ($p in $q.Posts) { $n++; if ($p.Body.Contains($role) -or $p.Body -notmatch '"allowed_mentions":\{"parse":\[\]\}' -or ($p.Body | ConvertFrom-Json).content) { $bad++ } }
    }
    $q = Run 'announcements' 'preview' @($ok); if ($q.Out.Contains($role)) { $bad++ }
    Check 'role: no mention in changelog, downloads, development, tests, previews and pre-releases' ($bad -eq 0 -and $n -eq 8)
    $bad = 0; foreach ($x in '@everyone', '<@&123456789012345678>', '123', "$role,$role") { $env:DISCORD_RELEASE_ROLE_ID = $x; $q = Run 'announcements' 'send' @($ok); if ($q.Posts.Count -or $q.Error -notmatch 'not a Discord role ID') { $bad++ } }
    Check 'role: an invalid ID is refused before posting' ($bad -eq 0)
    $env:DISCORD_RELEASE_ROLE_ID = $null

    # ---- test and preview
    $env:GITHUB_EVENT_NAME = 'workflow_dispatch'; $bad = 0
    foreach ($c in 'announcements', 'changelog', 'downloads') {
        $q = Run $c 'test' @(Answer (Release ('word ' * 2000)))
        foreach ($p in $q.Posts) { $e = ($p.Body | ConvertFrom-Json).embeds[0]; if (-not $e.title.StartsWith('[TEST] ') -or -not $e.description.StartsWith('**TEST MESSAGE') -or $e.description.Length -gt 4096 -or $p.Url -notlike '/api/webhooks/42/*') { $bad++ } }
        if (-not $q.Posts.Count) { $bad++ }
        $q = Run $c 'send' @($ok); if ($q.Seen.Count -or $q.Error -notmatch 'only sent by a published release') { $bad++ }
    }
    Check 'test mode: every message is marked; a manual run cannot send real release messages' ($bad -eq 0)
    $bad = 0; $env:GITHUB_ACTIONS = 'true'; $env:GITHUB_STEP_SUMMARY = [IO.Path]::GetTempFileName()
    foreach ($h in $hook, $null) {
        $env:DISCORD_WEBHOOK = $h
        foreach ($c in 'announcements', 'changelog', 'downloads', 'development') {
            $q = Run $c 'preview' $(if ($c -ne 'development') { @($ok) } else { @() })
            if ($q.Error -or @($q.Seen | Where-Object { $_.Url -notlike '/repos/*' }).Count -or $q.Out -notmatch 'nothing is posted') { $bad++ }
        }
    }
    $sum = Get-Content $env:GITHUB_STEP_SUMMARY -Raw; Remove-Item $env:GITHUB_STEP_SUMMARY; $env:GITHUB_STEP_SUMMARY = $null; $env:GITHUB_ACTIONS = $null; $script:printed += $sum
    Check 'preview: no request to Discord at all, with or without a webhook' ($bad -eq 0 -and $sum.Contains('### Preview: changelog'))
    $env:DISCORD_WEBHOOK = " $hook`n"; $env:GITHUB_EVENT_NAME = 'release'

    # ---- errors and rate limits
    $r = Run 'announcements' 'send' @($ok, @{ Status = 429; Body = '{"message":"You are being rate limited.","retry_after":1.5,"global":false}' })
    Check 'rate limit: waits for retry_after, then posts' (-not $r.Error -and $r.Posts.Count -eq 2 -and $r.Waits.Count -eq 1 -and $r.Waits[0] -eq 1.75)
    $r = Run 'announcements' 'send' @($ok, @{ Status = 429; Body = '<html>'; Headers = @{ 'Retry-After' = '7' } })
    Check 'rate limit without JSON: Retry-After header' (-not $r.Error -and $r.Waits[0] -eq 7.25)
    $r = Run 'announcements' 'send' @($ok, @{ Status = 429; Body = '{"retry_after":4000}' })
    Check 'rate limit of over five minutes: fails instead of blocking' ($r.Error -match 'rate limited for 4000 seconds' -and $r.Posts.Count -eq 1)
    $r = Run 'changelog' 'send' @((Answer (Release $long)), @{ Status = 200; Body = '{}'; Headers = @{ 'X-RateLimit-Remaining' = '0'; 'X-RateLimit-Reset-After' = '2.5' } })
    Check 'used-up bucket: waits before the next part' (-not $r.Error -and $r.Posts.Count -gt 3 -and $r.Waits.Count -eq 1 -and $r.Waits[0] -eq 2.5)
    $r = Run 'announcements' 'send' @($ok, @{ Status = 502; Body = 'bad gateway' }, @{ Status = 0 })
    Check 'server and network errors: retried with growing pauses' (-not $r.Error -and $r.Posts.Count -eq 3 -and ($r.Waits -join ',') -eq '2,4')
    $r = Run 'announcements' 'send' @($ok, @{ Status = 503; Body = '{"message":"busy {x} {0}","errors":{"a":{"b":"c"}}}' })
    Check 'braces in an error text do not break the retry' (-not $r.Error -and $r.Posts.Count -eq 2 -and $r.Out.Contains('busy {x} {0}'))
    $r = Run 'announcements' 'send' (@($ok) + @(1..6 | ForEach-Object { @{ Status = 500; Body = '' } }))
    Check 'permanent server error: gives up after six attempts' ($r.Error -match 'after 6 attempts: HTTP 500' -and $r.Posts.Count -eq 6)
    $r = Run 'announcements' 'send' @($ok, @{ Status = 400; Body = '{"message":"Invalid Form Body","code":50035,"errors":{"embeds":{"0":{"title":"too long"}}}}' })
    Check 'rejected message: not repeated, reason shown' ($r.Error -match 'HTTP 400, Invalid Form Body \(code 50035\).*too long' -and $r.Posts.Count -eq 1)
    $r = Run 'changelog' 'send' @((Answer (Release $long)), @{ Status = 200; Body = '{}' }, @{ Status = 404; Body = "{`"message`":`"Unknown Webhook $token`",`"code`":10015}" })
    Check 'deleted webhook: clear error with progress, token removed' ($r.Error -match 'webhook was deleted' -and $r.Error -match '\[1 of \d+ messages were posted\]' -and -not $r.Error.Contains($token) -and $r.Posts.Count -eq 2)
    $r = Run 'announcements' 'send' @(@{ Status = 404; Body = '{"message":"Not Found"}' }) 'v9/..?x'
    Check 'unknown tag: nothing posted, tag escaped' ($r.Error -match 'GitHub release request failed: HTTP 404' -and $r.Error -notmatch 'webhook' -and $r.Posts.Count -eq 0 -and $r.Seen[0].Url -match 'tags/v9%2F\.\.%3Fx$')

    $r = Run 'announcements' 'send' @($ok, @{ Status = 400; Body = "{`"message`":`"$hook`",`"errors`":{`"a`":`"$('z ' * 240)$token`"}}" })
    Check 'secret at the cut of a long error text: removed before shortening' ($r.Error -match 'HTTP 400' -and -not $r.Error.Contains('SECRET'))

    # ---- secrets and entry point
    $env:DISCORD_WEBHOOK = $null; $a = (Run 'announcements' 'send' @($ok)).Error
    $env:DISCORD_WEBHOOK = "https://evil.example/api/webhooks/1/$token"; $b = Run 'announcements' 'send' @($ok)
    Check 'missing or foreign webhook URL: refused, not shown' ($a -match 'missing or empty' -and $b.Error -match 'not a Discord webhook URL' -and -not ($b.Error + $b.Out).Contains('evil') -and $b.Posts.Count -eq 0)
    $good = 'https://discord.com/api/webhooks/1/ab-c_D', 'https://discordapp.com/api/v10/webhooks/1/x', 'https://canary.discord.com/api/webhooks/1/x'
    $wrong = 'http://discord.com/api/webhooks/1/x', 'https://discord.com.evil.example/api/webhooks/1/x', 'https://discord.com/api/webhooks/1/x?y=1', 'https://discord.com@evil.example/api/webhooks/1/x'
    Check 'only real Discord webhook URLs are accepted' (-not @($good | Where-Object { $_ -notmatch $realPattern }) -and -not @($wrong | Where-Object { $_ -match $realPattern }))
    $exe = (Get-Process -Id $PID).Path; $env:DISCORD_WEBHOOK = "http://127.0.0.1:$port/$token"; $env:GITHUB_ACTIONS = 'true'; $env:NOTIFY_MESSAGE = "a`n::error::injected"
    $seen.Clear(); $o = & $exe -NoProfile -ExecutionPolicy Bypass -File "$repo\tools\discord-notify.ps1" -Channel development -Mode send | Out-String
    Check 'script run: exit code 1, one error annotation, no secret, nothing posted' ($LASTEXITCODE -eq 1 -and $o.Trim() -match '^::error title=Discord notification \(development\)::The webhook secret' -and -not $o.Contains($token) -and $seen.Count -eq 0)
    $o = & $exe -NoProfile -ExecutionPolicy Bypass -File "$repo\tools\discord-notify.ps1" -Channel development -Mode preview | Out-String
    Check 'preview output cannot inject workflow commands' (-not ($o -split "`r?`n" | Where-Object { $_ -match '^\s*::' -and $_ -notmatch '^::error title=Discord' }))

    $script:printed += $o
    Check 'no part of a webhook or token in anything printed by all runs above' ($script:printed.Length -gt 5000 -and $script:printed -cnotmatch 'SECRET|token_0123|gh-secret|webhooks/42')

    # ---- workflow files
    $rel = Get-Content "$repo\.github\workflows\discord-release.yml" -Raw; $dev = Get-Content "$repo\.github\workflows\discord-development.yml" -Raw; $all = $rel + $dev
    Check 'workflows: published releases and manual runs are the only triggers' ($rel -match '(?m)^    types: \[published\]' -and $all -notmatch '(?m)^\s+(push|pull_request|pull_request_target|schedule|workflow_run|create):')
    Check 'workflows: read-only permission, pinned actions, no expression inside a script' ([regex]::Matches($all, '(?m)^permissions:\r?\n  contents: read\r?$').Count -eq 2 -and $all -notmatch ': write' -and -not @([regex]::Matches($all, 'uses: \S+') | Where-Object { $_.Value -notmatch '@[0-9a-f]{40}$' }) -and $all -notmatch 'run: [^\r\n]*\$\{\{')
    $test = $rel.Substring($rel.IndexOf("`n  test:")); $steps = @($test -split '(?m)^      - ' | Where-Object { $_ -match '-Mode' }); $bad = 0
    if ($steps.Count -ne 5 -or $test -match '-Mode send' -or $steps[0] -match 'secrets\.' -or $steps[0] -notmatch '-Mode preview') { $bad++ }
    foreach ($x in $steps | Select-Object -Skip 1) {
        $d = [regex]::Match($x, "if: inputs\.destination == '(\w+)'").Groups[1].Value; $k = [regex]::Matches($x, 'secrets\.(\w+)')
        if (-not $d -or $k.Count -ne 1 -or $k[0].Groups[1].Value -cne "DISCORD_$($d.ToUpperInvariant())_WEBHOOK" -or $x -notmatch '-Mode test') { $bad++ }
    }
    Check 'workflows: preview has no secret; a test step has only the webhook of the chosen destination' ($bad -eq 0 -and $rel -match '(?m)^        default: none' -and $dev -match '!inputs\.preview_only && secrets\.')
    Check 'workflows: the role ID reaches the real announcement only' ([regex]::Matches($all, 'vars\.DISCORD_RELEASE_ROLE_ID').Count -eq 1 -and $rel.IndexOf('vars.DISCORD_RELEASE_ROLE_ID') -lt $rel.IndexOf("`n  changelog:"))
}
finally { $listener.Stop(); $listener.Close(); $ps.Dispose(); foreach ($n in 'DISCORD_WEBHOOK', 'GITHUB_TOKEN', 'GITHUB_ACTIONS', 'GITHUB_EVENT_NAME', 'DISCORD_RELEASE_ROLE_ID', 'NOTIFY_TITLE', 'NOTIFY_MESSAGE') { [Environment]::SetEnvironmentVariable($n, $null) } }
Write-Host "RESULT: $script:pass passed, $script:fail failed"; if ($script:fail) { exit 1 } else { exit 0 }
