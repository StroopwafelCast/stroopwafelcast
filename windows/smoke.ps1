# The Windows installer's smoke test on a CI runner (docs/windows.md), the counterpart of image.yml's checks: installs
# it, then checks the service, the server, the firewall rule, ffmpeg (with what the NVENC path uses: the runner has no
# GPU), the notices and the data folder's permissions; runs a film with a non-ASCII name through a scan, ffprobe and a
# conversion; stops and starts the service, installs over itself, and uninstalls (keeping the data).
#   Usage (PowerShell 7, as administrator): windows/smoke.ps1 -Installer <setup.exe> -Version <version>
param(
    [Parameter(Mandatory)] [string] $Installer,
    [Parameter(Mandatory)] [string] $Version
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$app = Join-Path $env:ProgramFiles 'StroopwafelCast'
$data = Join-Path $env:ProgramData 'StroopwafelCast'
$temp = $env:RUNNER_TEMP ?? $env:TEMP
$base = 'http://localhost:8097'
$e = [char]0xE9 # é, kept out of this file's own encoding

function Check([bool] $ok, [string] $what) {
    if (-not $ok) { throw "FAILED: $what" }
    Write-Host "ok: $what"
}

function Wait-Until([scriptblock] $test, [int] $seconds, [string] $what) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try { if (& $test) { Write-Host "ok: $what"; return } } catch { }
        Start-Sleep -Seconds 1
    }
    throw "FAILED: $what (waited $seconds s)"
}

function Install {
    $p = Start-Process -FilePath $Installer -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$temp\install.log" -Wait -PassThru
    Check ($p.ExitCode -eq 0) "the installer finished (exit code $($p.ExitCode))"
}

function Health { Invoke-RestMethod "$base/api/health" -TimeoutSec 5 }

$session = New-Object Microsoft.PowerShell.Commands.WebRequestSession
function Api([string] $method, [string] $path, $body = $null) {
    $request = @{ Method = $method; Uri = "$base$path"; WebSession = $session; TimeoutSec = 30; Headers = @{ 'X-StroopwafelCast-Request' = '1' } }
    if ($null -ne $body) {
        $request.Body = [Text.Encoding]::UTF8.GetBytes(($body | ConvertTo-Json -Depth 5))
        $request.ContentType = 'application/json; charset=utf-8'
    }
    Invoke-RestMethod @request
}

# A JSON list as its items: Invoke-RestMethod hands it back as one object, so @(...) would wrap the whole list.
function ApiList([string] $path) { @(Api GET $path | ForEach-Object { $_ }) }

# ---- Install ----------------------------------------------------------------------------------------------------
Install
$service = Get-CimInstance Win32_Service -Filter "Name='StroopwafelCast'"
Check ($null -ne $service) 'the service exists'
Check ($service.State -eq 'Running') "it runs ($($service.State))"
Check ($service.StartName -eq 'LocalSystem') "as LocalSystem ($($service.StartName))"
Check ($service.StartMode -eq 'Auto' -and $service.DelayedAutoStart) 'it starts with Windows, delayed'
Wait-Until { (Health).status -eq 'ok' } 60 'the server answers on 8097'
Check ((Health).version -eq $Version) "its version is $Version"
Check ((Invoke-WebRequest "$base/" -TimeoutSec 10).Content -like '*<div id="root">*') 'it serves the web app'

$rule = Get-NetFirewallRule -DisplayName 'StroopwafelCast' -ErrorAction SilentlyContinue
Check ($null -ne $rule -and "$($rule.Enabled)" -eq 'True' -and "$($rule.Direction)" -eq 'Inbound') 'the firewall lets it in'
Check ("$($rule.Profile)" -match 'Private' -and "$($rule.Profile)" -notmatch 'Public') "on private and domain networks only ($($rule.Profile))"

# ---- ffmpeg and the notices ---------------------------------------------------------------------------------------
$ffmpeg = Join-Path $app 'ffmpeg\ffmpeg.exe'
$ffprobe = Join-Path $app 'ffmpeg\ffprobe.exe'
Check ((& $ffprobe -version | Select-Object -First 1) -like 'ffprobe version*') 'ffprobe.exe runs'
$filters = (& $ffmpeg -hide_banner -filters) -join "`n"
foreach ($filter in 'scale_cuda', 'pad_cuda', 'tonemap_cuda', 'overlay_cuda', 'transpose_cuda', 'bwdif_cuda', 'tonemapx') {
    Check ($filters -match "\s$filter\s") "ffmpeg has $filter"
}
Check (((& $ffmpeg -hide_banner -encoders) -join "`n") -match '\sh264_nvenc\s') 'ffmpeg has h264_nvenc'

foreach ($file in 'third-party-programs\jellyfin-ffmpeg\README', 'third-party-programs\jellyfin-ffmpeg\COPYING.GPLv3',
    'third-party-programs\jellyfin-ffmpeg\copyright', 'third-party-programs\dotnet\LICENSE.txt', 'wwwroot\third-party\web.json') {
    $path = Join-Path $app $file
    Check ((Test-Path $path) -and (Get-Item $path).Length -gt 0) "$file is there"
}
Check (Test-Path (Join-Path $app 'third-party\Serilog')) 'the packages'' notices are there'

# ---- The data folder ----------------------------------------------------------------------------------------------
$acl = Get-Acl $data
$sids = $acl.Access | ForEach-Object { $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value } | Sort-Object -Unique
Check $acl.AreAccessRulesProtected 'the data folder inherits no permissions'
Check (($sids -join ',') -eq 'S-1-5-18,S-1-5-32-544') "only SYSTEM and Administrators may open it ($($sids -join ', '))"
Check (Test-Path (Join-Path $data 'settings.json')) 'a starter settings.json is there'
Check (Test-Path (Join-Path $data 'stroopwafelcast.db')) 'the database is there'

# ---- A film: scan, ffprobe, a conversion --------------------------------------------------------------------------
$media = Join-Path $env:SystemDrive 'smoke-media'
$folder = Join-Path $media "Am$($e)lie (2001)"
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$film = Join-Path $folder "Am$($e)lie (2001).mkv"
& $ffmpeg -hide_banner -loglevel error -f lavfi -i 'testsrc2=size=1280x720:rate=25' -f lavfi -i 'sine=frequency=440:sample_rate=48000' `
    -t 6 -c:v libx264 -pix_fmt yuv420p -c:a aac -metadata:s:a:0 language=fra -metadata:s:a:0 "title=Commentaire sp$($e)cial" -y $film
Check (Test-Path -LiteralPath $film) 'a test film was made'

Api POST '/api/setup' @{ username = 'smoke'; password = 'smoke-test-password' } | Out-Null
$library = Api POST '/api/libraries' @{
    name = 'Films'; type = 'Movies'; paths = @($media); metadataLanguage = 'en-US'
    fetchFromInternet = $false; seekPreviews = $false; findIntros = $false; autoCollections = $false
}
Check ($library.folders[0].path -eq $media) "a library on $media"
Wait-Until { (ApiList "/api/items?libraryId=$($library.id)").Count -gt 0 } 120 'the scan found the film'
$item = (ApiList "/api/items?libraryId=$($library.id)")[0]
Check ($item.title -eq "Am$($e)lie") "named after its folder ($($item.title))"
Wait-Until { (Api GET "/api/items/$($item.id)/playback").duration -gt 5 } 60 'ffprobe read it'
$info = Api GET "/api/items/$($item.id)/playback"
Check ($info.audio[0].label -like "*sp$($e)cial*") "ffprobe's output was read as UTF-8 ($($info.audio[0].label))"

$converted = Join-Path $temp 'converted.mp4'
Invoke-WebRequest "$base/api/files/$($info.fileId)/remux?video=transcode" -WebSession $session -OutFile $converted -TimeoutSec 120
Check ((Get-Item $converted).Length -gt 10000) "a conversion streamed ($((Get-Item $converted).Length) bytes)"

# ---- Stop, start, upgrade -----------------------------------------------------------------------------------------
Stop-Service StroopwafelCast
Check ($null -eq (Get-Process ffmpeg, ffprobe -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$app\*" })) 'no ffmpeg is left after a stop'
Start-Service StroopwafelCast
Wait-Until { (Health).status -eq 'ok' } 60 'it answers again after a start'
Check ((ApiList '/api/libraries').Count -eq 1) 'still signed in, with the library'

Install
Check ((Get-Service StroopwafelCast).Status -eq 'Running') 'installing over itself leaves it running'
Wait-Until { (Health).status -eq 'ok' } 60 'and answering'
Check ((ApiList '/api/libraries').Count -eq 1) 'with the data kept'

# ---- Uninstall ----------------------------------------------------------------------------------------------------
$uninstaller = Join-Path $app 'unins000.exe'
# The uninstaller copies itself to a temporary folder and returns at once: wait for what it does.
Start-Process -FilePath $uninstaller -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait
Wait-Until { -not (Get-Service StroopwafelCast -ErrorAction SilentlyContinue) -and -not (Test-Path $uninstaller) } 120 'uninstalling removes the service and the program'
Check ($null -eq (Get-NetFirewallRule -DisplayName 'StroopwafelCast' -ErrorAction SilentlyContinue)) 'and the firewall rule'
Check (Test-Path (Join-Path $data 'stroopwafelcast.db')) 'and keeps the data (the default answer)'
Write-Host 'Smoke test passed.'
