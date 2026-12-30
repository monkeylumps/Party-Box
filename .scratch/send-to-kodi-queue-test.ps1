<#
.SYNOPSIS
    Queue test for the SendToKodi Kodi plugin via Kodi's JSON-RPC API.

.DESCRIPTION
    Reads KODI_WEB_USER / KODI_WEB_PASS / PI_HOST from a .env file, then curls
    two Player.Open requests at http://<host>:8080/jsonrpc using the
    plugin://plugin.video.sendtokodi/?action=queue&url=... form, so the items
    are appended to Kodi's playlist instead of interrupting playback.

    Docs: https://firsttris.github.io/plugin.video.sendtokodi/integration.html

.EXAMPLE
    .\send-to-kodi-queue-test.ps1
    .\send-to-kodi-queue-test.ps1 -EnvFile C:\dev\Party-Box\.scratch\.env
#>
param(
    [string]$EnvFile = 'C:\dev\Party-Box\.scratch\.env',
    [string]$KodiPort = '8080'
)

$ErrorActionPreference = 'Stop'

# --- Load .env -------------------------------------------------------------
if (-not (Test-Path $EnvFile)) { throw ".env file not found: $EnvFile" }

$envVars = @{}
Get-Content $EnvFile | ForEach-Object {
    if ($_ -match '^\s*([^#=\s][^=]*)\s*=\s*(.*)\s*$') {
        $name  = $Matches[1].Trim()
        $value = $Matches[2].Trim().Trim('"').Trim("'")
        $envVars[$name] = $value
    }
}

$kodiHost = $envVars['PI_HOST']          # NOTE: $host is a reserved PS variable
$kodiUser = $envVars['KODI_WEB_USER']
$kodiPass = $envVars['KODI_WEB_PASS']

if (-not $kodiHost -or -not $kodiUser -or -not $kodiPass) {
    throw "Missing PI_HOST / KODI_WEB_USER / KODI_WEB_PASS in $EnvFile"
}

$endpoint = "http://${kodiHost}:$KodiPort/jsonrpc"
Write-Host "Kodi endpoint: $endpoint (user: $kodiUser)"

# PowerShell 5.1 mangles double quotes when passing JSON inline to native exes,
# so bodies go through temp files with curl's --data @file form.
function Invoke-KodiJsonRpc {
    param([string]$Body)
    $tmp = New-TemporaryFile
    try {
        [System.IO.File]::WriteAllText($tmp.FullName, $Body)
        $response = & curl.exe -s -u "${kodiUser}:${kodiPass}" `
            -H 'Content-Type: application/json' `
            -X POST $endpoint `
            --data "@$($tmp.FullName)"
        if ($LASTEXITCODE -ne 0) { throw "curl failed with exit code $LASTEXITCODE" }
        if (-not $response)      { throw "Empty response from Kodi (is HTTP control enabled on $kodiHost`:$KodiPort?)" }
        return $response
    } finally {
        Remove-Item $tmp.FullName -ErrorAction SilentlyContinue
    }
}

# --- Helper: send one plugin URL to Kodi -----------------------------------
function Send-PluginUrl {
    param(
        [string]$MediaUrl,
        [string]$Title,
        [int]$Id
    )

    # Encode the target URL completely (like urllib.parse.quote(url, safe='')),
    # otherwise an '&' inside the media URL would be read as a plugin parameter.
    $encodedUrl   = [uri]::EscapeDataString($MediaUrl)
    $encodedTitle = [uri]::EscapeDataString($Title)

    $pluginUrl = "plugin://plugin.video.sendtokodi/?action=queue&url=$encodedUrl&title=$encodedTitle"

    $body = [ordered]@{
        jsonrpc = '2.0'
        id      = $Id
        method  = 'Player.Open'
        params  = [ordered]@{
            item = [ordered]@{ file = $pluginUrl }
        }
    } | ConvertTo-Json -Depth 5 -Compress

    Write-Host "`n[$Id] Queuing: $Title"
    Write-Host "    $MediaUrl"

    $response = Invoke-KodiJsonRpc -Body $body

    Write-Host "    Response: $response"
    return $response | ConvertFrom-Json
}

# --- Queue two test URLs ---------------------------------------------------
$testItems = @(
    @{ Url = 'https://www.youtube.com/watch?v=TLNdBIRTNM4';                                    Title = '[Test] YouTube - Booka Shade' }
    @{ Url = 'https://www.youtube.com/watch?v=l6E6sSblQOs&list=RDl6E6sSblQOs&start_radio=1'; Title = '[Test] YouTube - Booka Shade2' }
    @{ Url = 'https://www.youtube.com/watch?v=l6E6sSblQOs&list=RDEMSyl7HPtS0fMBDG_hbE2V1g&start_radio=1&rv=l6E6sSblQOs'; Title = '[Test] YouTube - Booka Shade3' }
)

$results = foreach ($i in 0..($testItems.Count - 1)) {
    Send-PluginUrl -MediaUrl $testItems[$i].Url -Title $testItems[$i].Title -Id ($i + 1)
}

$failed = $results | Where-Object { $_.error }
if ($failed) {
    Write-Host "`nSome requests were rejected by Kodi:" -ForegroundColor Red
    $failed | ForEach-Object { Write-Host "  id $($_.id): $($_.error.message)" }
    exit 1
}

# --- Verify the queue now contains the items -------------------------------
# NOTE: SendToKodi's action=queue adds to xbmc.PlayList(1), which JSON-RPC
# exposes as playlistid 1 (not the default video playlist 0).
Write-Host "`n--- Current Kodi queue (playlist 1) ---"
$playlistBody = '{"jsonrpc":"2.0","id":99,"method":"Playlist.GetItems","params":{"properties":["title"],"playlistid":1}}'
$playlist = Invoke-KodiJsonRpc -Body $playlistBody | ConvertFrom-Json

if ($playlist.result.items) {
    $playlist.result.items | ForEach-Object { Write-Host "  - $($_.title)" }
    Write-Host "Total items in queue: $($playlist.result.limits.total)"
} else {
    Write-Host "  (queue empty - check the Kodi screen)"
}

Write-Host "`nDone. Queued items resolve when reached; failures show on the Kodi screen, not in the JSON-RPC response."