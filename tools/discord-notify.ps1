# Discord notifications for releases and development updates. Called by .github\workflows\discord-*.yml; see docs\DISCORD_NOTIFICATIONS.md.
#   -Mode preview   (default) builds the messages and prints them; never contacts Discord and never reads the webhook
#   -Mode test      posts the messages, marked as a test, to the webhook of the destination chosen in the workflow
#   -Mode send      posts the messages; release messages only inside a run started by a published release
# Environment: DISCORD_WEBHOOK (secret), DISCORD_RELEASE_ROLE_ID (optional, announcements), GITHUB_TOKEN (optional),
# NOTIFY_TITLE and NOTIFY_MESSAGE (development channel).
# The webhook URL is a password: it never appears in output, and every error text passes Protect-Text.
# Runs in Windows PowerShell 5.1 and PowerShell 7. Keep this file ASCII. Dot-sourcing it only defines the functions (tests\discord-test.ps1).
param(
    [ValidateSet('announcements', 'changelog', 'downloads', 'development')][string]$Channel,
    [ValidateSet('preview', 'test', 'send')][string]$Mode = 'preview',
    [string]$Tag   # release tag; empty = latest release that is not a pre-release
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
if ($PSVersionTable.PSVersion.Major -lt 6) { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 }

# Maturity of the project: 'alpha', 'beta' or 'stable'. Change it in the commit that leaves the alpha; every release keeps the value of its tag.
$Maturity       = 'alpha'
$MaturityNames  = @{ alpha = 'Public alpha'; beta = 'Public beta'; stable = 'Stable release' }

$Brand          = 'StolenPlayer'
$FooterText     = 'StolenPlayer | Two-player co-op for Thief Simulator 2'
$NexusUrl       = 'https://www.nexusmods.com/thiefsimulator2/mods/10'
$Repository     = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'wake2201/stolenplayer' }
$ProjectUrl     = "https://github.com/$Repository"
$GitHubApi      = if ($env:GITHUB_API_URL) { $env:GITHUB_API_URL } else { 'https://api.github.com' }
$ColorRelease   = 0xE0922F   # amber accent of the F8 menu (MultiplayerMenu.Ui.cs, CAmber)
$ColorPre       = 0x8E9198   # muted grey of the F8 menu (CMuted)
$WebhookPattern = '^https://(?:ptb\.|canary\.)?discord(?:app)?\.com/api/(?:v\d+/)?webhooks/\d+/[\w-]+$'
$DescriptionMax = 4000       # Discord: 4096 per description, 6000 per message; one embed per message
$MaxAttempts    = 6
$MaxWaitSeconds = 300

# ---------------------------------------------------------------- text

function Limit-Text([string]$Text, [int]$Max) {
    if ($Text.Length -le $Max) { return $Text }
    $cut = $Text.LastIndexOf(' ', $Max - 3)
    if ($cut -lt $Max / 2) { $cut = $Max - 3; if ([char]::IsHighSurrogate($Text[$cut - 1])) { $cut-- } }
    $t = $Text.Substring(0, $cut).TrimEnd()
    $t = $t -replace '\[[^\]]*(\]\([^)]*)?$', ''   # a link cut in half
    if ([regex]::Matches($t, '\*\*').Count % 2) { $t = $t.Remove($t.LastIndexOf('**'), 2) }
    return $t.TrimEnd() + '...'
}

# GitHub Markdown that Discord does not render. Visible text is kept, code blocks stay as they are.
function Convert-Markdown([string]$Text) {
    $Text = ($Text -replace "`r`n?", "`n") -replace '(?s)<!--.*?-->', ''
    $fence = $false
    $lines = foreach ($line in $Text.Split("`n")) {
        if ($line -match '^\s*```') { $fence = -not $fence }
        elseif (-not $fence) {
            if ($line -match '^\s{0,3}#{4,6}\s+(.+?)\s*#*$') { $line = '**' + $Matches[1].Replace('**', '') + '**' }
            $line = $line -replace '!\[\]\(', '[Image](' -replace '!\[([^\]]+)\]\(', '[$1]('
        }
        $line
    }
    return ($lines -join "`n").Trim()
}

# Cuts at a heading, blank line, line end or space, in that order. A code block that spans two parts is closed and reopened.
function Split-Markdown([string]$Text, [int]$Limit = $DescriptionMax) {
    $max = $Limit - 4   # room for a closing fence
    $rest = $Text
    while ($rest.Length -gt $Limit) {
        $window = $rest.Substring(0, $max)
        $cut = $window.LastIndexOf("`n#")
        if ($cut -lt $max / 2) { $cut = $window.LastIndexOf("`n`n") }
        if ($cut -lt $max / 2) { $cut = $window.LastIndexOf("`n") }
        if ($cut -lt $max / 4) { $cut = $window.LastIndexOf(' ') }
        if ($cut -lt $max / 4) { $cut = $max; if ([char]::IsHighSurrogate($rest[$cut - 1])) { $cut-- } }
        $part = $rest.Substring(0, $cut).TrimEnd()
        $rest = $rest.Substring($cut)
        $fences = [regex]::Matches($part, '(?m)^\s*```([\w+-]{0,20})')
        if ($fences.Count % 2) {
            $part += "`n" + '```'
            $rest = '```' + $fences[$fences.Count - 1].Groups[1].Value + "`n" + ($rest -replace '^\n', '')
        } else { $rest = $rest.TrimStart() }
        $part
    }
    if ($rest.Trim()) { $rest }
}

# First paragraph and first list of the release notes. A paragraph after the list is not a summary (for example "Installation").
function Get-ReleaseSummary([string]$Notes) {
    $intro = ''; $introDone = $false; $items = New-Object Collections.Generic.List[string]
    foreach ($line in (Convert-Markdown $Notes).Split("`n")) {
        $t = $line.Trim()
        if ($t -match '^```') { break }
        if ($t -match '^(#{1,3}\s|\*\*[^*]+\*\*:?$|[-*_]{3,}$|\||>)') { if ($items.Count) { break }; if ($intro) { $introDone = $true }; continue }
        if (-not $t) { if ($intro) { $introDone = $true }; continue }
        if ($t -match '^(?:[-*+]|\d+[.)])\s+(.+)$') { $introDone = $true; if ($line -notmatch '^(\s{2,}|\t)') { $items.Add($Matches[1]) }; continue }
        if ($items.Count) { if ($line -match '^\s') { $items[$items.Count - 1] += " $t"; continue }; break }
        if (-not $introDone) { $intro = "$intro $t".Trim() }
    }
    return @{ Intro = $intro; Items = $items.ToArray() }
}

function Format-Size([long]$Bytes) {
    $c = [Globalization.CultureInfo]::InvariantCulture
    if ($Bytes -ge 1MB) { return ($Bytes / 1MB).ToString('0.0', $c) + ' MB' }
    if ($Bytes -ge 1KB) { return ($Bytes / 1KB).ToString('0.0', $c) + ' KB' }
    return "$Bytes bytes"
}

function Format-Time($Value) {   # PowerShell 7 turns JSON dates into DateTime, 5.1 keeps the string
    if ($Value -is [DateTime]) { return $Value.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ') }
    return [string]$Value
}

# ---------------------------------------------------------------- messages

function New-Message([string]$Title, [string]$Description, [string]$Url, [int]$Color, $Time, $Fields) {
    $embed = [ordered]@{
        author = [ordered]@{ name = $Brand; url = $ProjectUrl }
        title = Limit-Text $Title 256; description = $Description; color = $Color
        footer = @{ text = $FooterText }; timestamp = Format-Time $Time
    }
    if ($Url) { $embed.url = $Url }
    if ($Fields) { $embed.fields = @($Fields) }
    # parse = @(): Discord resolves no user, role, @everyone or @here mention. Add-RoleMention is the only exception.
    return [ordered]@{ username = $Brand; allowed_mentions = @{ parse = @() }; embeds = @($embed) }
}

# The flag in GitHub decides; a tag such as v0.2.0-alpha.1 also counts, because the flag is easily forgotten.
function Test-Prerelease($Release) { return [bool]$Release.prerelease -or $Release.tag_name -match '^v?\d+(\.\d+)*-' }

# Only for a real announcement of a normal release (see Invoke-Notification). Discord may notify exactly this one role.
function Add-RoleMention($Message, [string]$RoleId) {
    $id = $RoleId.Trim()
    if (-not $id) { return }
    if ($id -notmatch '^\d{17,20}$') { throw 'DISCORD_RELEASE_ROLE_ID is not a Discord role ID (17 to 20 digits). Nothing was posted.' }
    $Message.content = "<@&$id>"
    $Message.allowed_mentions = [ordered]@{ parse = @(); roles = @($id) }
}

function New-ReleaseMessages([string]$Channel, $Release) {
    if (-not $MaturityNames.ContainsKey($Maturity)) { throw "Unknown maturity '$Maturity': use alpha, beta or stable." }
    $tag = $Release.tag_name; $pre = Test-Prerelease $Release
    $common = @{ Url = $Release.html_url; Time = $Release.published_at; Color = $(if ($pre) { $ColorPre } else { $ColorRelease }) }
    $prefix = if ($pre) { 'Pre-release: ' } else { '' }
    $stage = $MaturityNames[$Maturity]
    $type = if (-not $pre) { $stage } elseif ($Maturity -eq 'stable') { 'Pre-release' } else { "Pre-release ($($stage.ToLowerInvariant()))" }
    $suffix = if ($pre -or $Maturity -eq 'stable') { '' } else { " ($($stage.ToLowerInvariant()))" }
    $warning = if ($pre) { "**This is a pre-release for testing.** Expect bugs and back up your saves first.`n`n" } else { '' }
    $link = "[Read the full release notes]($($Release.html_url))"
    $info = @([ordered]@{ name = 'Version'; value = $tag; inline = $true }, [ordered]@{ name = 'Release type'; value = $type; inline = $true })

    if ($Channel -eq 'announcements') {
        $s = Get-ReleaseSummary $Release.body
        $text = if ($s.Intro) { (Limit-Text $s.Intro 1000) + "`n`n" } elseif (-not $s.Items) { "A new version of $Brand is available.`n`n" } else { '' }
        if ($s.Items) { $text += "**Highlights**`n" + ((@($s.Items) | Select-Object -First 5 | ForEach-Object { '- ' + (Limit-Text $_ 300) }) -join "`n") + "`n`n" }
        New-Message @common -Title "$prefix$Brand $tag is available$suffix" -Description "$warning$text$link" -Fields $info
    }
    elseif ($Channel -eq 'changelog') {
        $notes = Convert-Markdown $Release.body
        if (-not $notes) { $notes = 'No release notes were provided for this version.' }
        $parts = @(Split-Markdown "$warning$notes")
        for ($i = 0; $i -lt $parts.Count; $i++) {
            $n = if ($parts.Count -gt 1) { " ($($i + 1)/$($parts.Count))" } else { '' }
            New-Message @common -Title "$prefix$Brand $tag changelog$suffix$n" -Description $parts[$i]
        }
    }
    else {
        $text = "${warning}Both players need the same mod version. GitHub's automatic source code archives do not contain the compiled mod.`n`n**GitHub downloads**"
        $assets = @($Release.assets | Where-Object { $_ -and $_.state -eq 'uploaded' } | Sort-Object @{ Expression = { $_.name -notlike '*.zip' } }, name)
        if (-not $assets) { $text += "`nNo files are attached to this release." }
        for ($i = 0; $i -lt $assets.Count; $i++) {
            $line = "`n- [$($assets[$i].name -replace '([\[\]])', '\$1')]($($assets[$i].browser_download_url)) ($(Format-Size $assets[$i].size))"
            if ($text.Length + $line.Length -gt $DescriptionMax - 200) { $text += "`n- $($assets.Count - $i) more on the [release page]($($Release.html_url))"; break }
            $text += $line
        }
        $text += "`n`n**Other links**`n- [Nexus Mods]($NexusUrl)`n- [GitHub release page]($($Release.html_url))"
        New-Message @common -Title "${prefix}Download $Brand $tag$suffix" -Description $text -Fields $info
    }
}

function New-DevelopmentMessages([string]$Title, [string]$Message) {
    # The input box in GitHub has one line: \n starts a new line, \\n stays a literal \n (as in a Windows path).
    $Message = [regex]::Replace($Message, '\\\\n|\\n', { param($m) if ($m.Value.Length -eq 3) { '\n' } else { "`n" } })
    $Title = ($Title -replace '\s+', ' ').Trim(); $text = Convert-Markdown $Message
    if (-not $Title -or -not $text) { throw 'Title and message must not be empty.' }
    if ($Title.Length -gt 200) { throw "The title has $($Title.Length) characters; the limit is 200." }
    $parts = @(Split-Markdown $text)
    for ($i = 0; $i -lt $parts.Count; $i++) {
        $n = if ($parts.Count -gt 1) { " ($($i + 1)/$($parts.Count))" } else { '' }
        New-Message -Title "Development update: $Title$n" -Description $parts[$i] -Url $ProjectUrl -Color $ColorRelease -Time ([DateTime]::UtcNow)
    }
}

# ---------------------------------------------------------------- HTTP

function Wait-Seconds([double]$Seconds) { Start-Sleep -Milliseconds ([int]($Seconds * 1000)) }

function Protect-Text([string]$Text) {
    foreach ($secret in @($env:DISCORD_WEBHOOK, $env:GITHUB_TOKEN)) {
        if (-not $secret) { continue }
        $Text = $Text.Replace($secret.Trim(), '[redacted]')
        if ($secret -match '/webhooks/\d+/([^/?\s]+)') { $Text = $Text.Replace($Matches[1], '[redacted]') }
    }
    return $Text
}

function Get-Header($Response, [string]$Name) {
    $values = $null
    if ($Response.Headers.TryGetValues($Name, [ref]$values)) { return [string]@($values)[0] }
}

function ConvertTo-Seconds($Value) {
    if ($null -eq $Value) { return }
    $d = 0.0
    if ([double]::TryParse([string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0}', $Value), 'Float', [Globalization.CultureInfo]::InvariantCulture, [ref]$d) -and $d -ge 0) { return $d }
}

# Retries rate limits (after the time the server asks for), server errors and network errors. Every other status is final.
# A network error can hide a message that did arrive, so a retry may post it twice; losing it silently would be worse.
function Invoke-Api([string]$What, [string]$Method, [string]$Uri, [string]$Json, [string]$Token) {
    for ($attempt = 1; ; $attempt++) {
        $request = New-Object Net.Http.HttpRequestMessage ((New-Object Net.Http.HttpMethod $Method), $Uri)
        [void]$request.Headers.TryAddWithoutValidation('User-Agent', 'release-notifier/1.0')
        if ($Token) { [void]$request.Headers.TryAddWithoutValidation('Authorization', "Bearer $Token") }
        if ($Json) { $request.Content = New-Object Net.Http.StringContent ($Json, [Text.Encoding]::UTF8, 'application/json') }
        $response = $null; $status = 0; $data = $null; $wait = [Math]::Pow(2, $attempt)
        try {
            $response = $script:Http.SendAsync($request).GetAwaiter().GetResult()
            $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
            $status = [int]$response.StatusCode
        } catch {
            $problem = 'network error (' + $_.Exception.GetBaseException().GetType().Name + ')'
        }
        if ($status) {
            try { $data = $body | ConvertFrom-Json } catch { $data = $null }   # a proxy in front of the API may answer with HTML
            if ($status -ge 200 -and $status -lt 300) { return @{ Data = $data; Response = $response } }
            $problem = "HTTP $status"
            if ($data.message) { $problem += ", $($data.message)" }
            if ($data.code) { $problem += " (code $($data.code))" }
            if ($data.errors) { $problem += ' ' + (Limit-Text (Protect-Text ($data.errors | ConvertTo-Json -Depth 10 -Compress)) 500) }
            if ($status -eq 429) {
                $asked = ConvertTo-Seconds $data.retry_after
                if ($null -eq $asked) { $asked = ConvertTo-Seconds (Get-Header $response 'Retry-After') }
                if ($null -ne $asked) { $wait = $asked + 0.25 }
                if ($wait -gt $MaxWaitSeconds) { throw "$What failed: rate limited for $([int]$wait) seconds. Run the job again later." }
            }
            elseif ($status -lt 500) {
                if ($status -in 401, 404 -and $What -like 'Discord*') { $problem += '. The webhook was deleted or the repository secret is wrong.' }
                throw "$What failed: $problem"
            }
        }
        if ($attempt -ge $MaxAttempts) { throw "$What failed after $attempt attempts: $problem" }
        Write-Host ((Protect-Text "$What`: $problem; next attempt in $([Math]::Round($wait, 1)) s") -replace '\s+', ' ')
        Wait-Seconds $wait
    }
}

function Get-Webhook {
    $url = "$env:DISCORD_WEBHOOK".Trim()
    if (-not $url) { throw 'The webhook secret for this channel is missing or empty.' }
    if ($url -notmatch $WebhookPattern) { throw 'The webhook secret for this channel is not a Discord webhook URL.' }
    return $url
}

function Get-Release([string]$Tag) {
    $path = if ($Tag) { 'tags/' + [Uri]::EscapeDataString($Tag) } else { 'latest' }
    return (Invoke-Api 'GitHub release request' 'GET' "$GitHubApi/repos/$Repository/releases/$path" '' $env:GITHUB_TOKEN).Data
}

function Send-Messages($Messages) {
    $url = Get-Webhook; $count = @($Messages).Count
    for ($i = 1; $i -le $count; $i++) {
        $json = @($Messages)[$i - 1] | ConvertTo-Json -Depth 10 -Compress
        # wait=true: Discord confirms that the message was stored, or reports the error
        try { $r = Invoke-Api "Discord message $i of $count" 'POST' "${url}?wait=true" $json }
        catch { throw "$($_.Exception.Message) [$($i - 1) of $count messages were posted]" }
        Write-Host "Posted message $i of $count."
        if ($i -lt $count -and (Get-Header $r.Response 'X-RateLimit-Remaining') -eq '0') {
            $reset = ConvertTo-Seconds (Get-Header $r.Response 'X-RateLimit-Reset-After')
            if ($reset) { Wait-Seconds ([Math]::Min($reset, $MaxWaitSeconds)) }
        }
    }
}

function Show-Preview([string]$Channel, $Messages) {
    $json = ConvertTo-Json -InputObject @($Messages) -Depth 10
    Write-Host "Preview for $Channel, $(@($Messages).Count) message(s), nothing is posted:"
    Write-Host $json
    if ($env:GITHUB_STEP_SUMMARY) {
        [IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, "### Preview: $Channel`n`n" + '```json' + "`n$json`n" + '```' + "`n`n")
    }
}

function Add-TestMark($Message) {
    $e = $Message.embeds[0]
    $e.title = Limit-Text "[TEST] $($e.title)" 256
    $e.description = "**TEST MESSAGE - not a real release.**`n`n$($e.description)"   # fits: 4096 - $DescriptionMax
}

function Invoke-Notification([string]$Channel, [string]$Mode, [string]$Tag) {
    if (-not $Channel) { throw 'Pass -Channel.' }
    if ($Mode -eq 'send' -and $Channel -ne 'development' -and $env:GITHUB_EVENT_NAME -ne 'release') { throw 'Release messages are only sent by a published release. Use -Mode preview or -Mode test.' }
    $handler = New-Object Net.Http.HttpClientHandler; $handler.AllowAutoRedirect = $false
    $script:Http = New-Object Net.Http.HttpClient $handler; $script:Http.Timeout = [TimeSpan]::FromSeconds(30)
    try {
        if ($Channel -eq 'development') { $messages = @(New-DevelopmentMessages $env:NOTIFY_TITLE $env:NOTIFY_MESSAGE) }
        else { $release = Get-Release $Tag; $messages = @(New-ReleaseMessages $Channel $release) }
        if ($Mode -eq 'preview') { Show-Preview $Channel $messages; return }
        if ($Mode -eq 'test') { foreach ($m in $messages) { Add-TestMark $m } }
        elseif ($Channel -eq 'announcements' -and -not (Test-Prerelease $release)) { Add-RoleMention $messages[0] $env:DISCORD_RELEASE_ROLE_ID }
        Send-Messages $messages
    } finally { $script:Http.Dispose() }
}

if ($MyInvocation.InvocationName -ne '.') {
    try { Invoke-Notification $Channel $Mode $Tag }
    catch {
        $text = (Protect-Text $_.Exception.Message) -replace '\s+', ' '
        if ($env:GITHUB_ACTIONS -eq 'true') { Write-Host "::error title=Discord notification ($Channel)::$($text.Replace('%', '%25'))" } else { Write-Host "ERROR: $text" }
        exit 1
    }
}
