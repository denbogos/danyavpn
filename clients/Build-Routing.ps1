#Requires -Version 7
<#
.SYNOPSIS
  Собирает профили маршрутизации из clients\common\ai-domains.txt:
   - Happ: режим A (всё через VPN) и режим B (только ИИ) + ссылки happ://routing/onadd/...
   - v2rayN / v2rayNG: правила для режима B.
  Секретов в результатах нет. Файлы кладутся в clients\generated\.
.PARAMETER IncludeGoogle
  Добавить в режим B весь Google (google.com, googleapis.com, gstatic.com...).
  Нужно, если Gemini в режиме B пишет «недоступно в вашей стране».
#>
param(
    [switch]$IncludeGoogle,
    # Опционально: фиксированный IP сервера для прямого маршрута в сторонних клиентах (Happ/INCY).
    # В DanyaVPN (Windows и Android) активный сервер добавляется в direct автоматически.
    [string]$ServerIp = ''
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = Join-Path $root 'generated'
New-Item -ItemType Directory -Force $out | Out-Null

$domains = Get-Content (Join-Path $root 'common\ai-domains.txt') -Encoding utf8 |
    ForEach-Object { ($_ -replace '#.*$', '').Trim() } | Where-Object { $_ } | Select-Object -Unique
if ($IncludeGoogle) {
    $domains += 'google.com', 'googleapis.com', 'gstatic.com', 'googleusercontent.com', 'google.ru', 'withgoogle.com'
}
$proxySites = @($domains | ForEach-Object { "domain:$_" })
# Заблокированное или замедленное в РФ — тоже через VPN (категории есть в geosite Loyalsoldier).
# Большой список ru-blocked (runetfreedom) не берём: файл 85 МБ, и в нём YouTube — его на ПК обходит Zapret.
$proxySites += 'geosite:telegram', 'geosite:meta', 'geosite:twitter', 'geosite:discord', 'geosite:linkedin',
    'geosite:signal', 'geosite:rutracker', 'geosite:patreon', 'geosite:medium'
# Приложение Telegram ходит на IP без домена — нужен ещё geoip:telegram.
# Приложение 4PDA ходит на app.4pda.to:993 своим протоколом (без имени сайта), а сервер в РФ (Selectel):
# без этого правила его отправляет напрямую geoip:ru, и темы WhatsApp/Instagram отдают ошибку 451.
$proxyIp = @('geoip:telegram', '31.131.253.250/32')

function Merge-UniqueInsensitive([string[]]$base, $extra) {
    $list = [System.Collections.Generic.List[string]]::new()
    $seen = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($item in $base) {
        if ($item) {
            $s = ([string]$item).Trim()
            if ($s -and $seen.Add($s)) { $list.Add($s) }
        }
    }
    if ($extra) {
        foreach ($item in $extra) {
            if ($item) {
                $s = ([string]$item).Trim()
                if ($s -and $seen.Add($s)) { $list.Add($s) }
            }
        }
    }
    return $list.ToArray()
}

$overlayPath = Join-Path $root 'common\routing-overlay.json'
$overlay = if (Test-Path -LiteralPath $overlayPath) {
    Get-Content -LiteralPath $overlayPath -Raw -Encoding utf8 | ConvertFrom-Json
} else { $null }
if ($overlay) {
    $proxySites = Merge-UniqueInsensitive $proxySites $overlay.proxySites
    $proxyIp = Merge-UniqueInsensitive $proxyIp $overlay.proxyIp
}
$now = [string][DateTimeOffset]::UtcNow.ToUnixTimeSeconds()

# Геофайлы: geoip:private/ru/telegram, geosite:category-ru и категории сервисов выше
$geo = @{
    Geoipurl   = 'https://github.com/Loyalsoldier/v2ray-rules-dat/releases/latest/download/geoip.dat'
    Geositeurl = 'https://github.com/Loyalsoldier/v2ray-rules-dat/releases/latest/download/geosite.dat'
}

function New-HappProfile([string]$name, [bool]$global, [string[]]$proxy, [string[]]$directSites = @(), [string[]]$directIp = @(), [string[]]$proxyIpList = @()) {
    [ordered]@{
        Name              = $name
        GlobalProxy       = ($global ? 'true' : 'false')
        RouteOrder        = 'block-proxy-direct'
        # DNS для сайтов через VPN — Cloudflare DoH, запрос уходит через сервер
        RemoteDNSType     = 'DoH'
        RemoteDNSDomain   = 'https://1.1.1.1/dns-query'
        RemoteDNSIP       = '1.1.1.1'
        # DNS для прямых сайтов — Google DoH (как в Яндекс Браузере у пользователя)
        DomesticDNSType   = 'DoH'
        DomesticDNSDomain = 'https://8.8.8.8/dns-query'
        DomesticDNSIP     = '8.8.8.8'
        Geoipurl          = $geo.Geoipurl
        Geositeurl        = $geo.Geositeurl
        LastUpdated       = $now
        DnsHosts          = @{}
        DirectSites       = $directSites
        DirectIp          = @('geoip:private', '10.0.0.0/8', '172.16.0.0/12', '192.168.0.0/16', '169.254.0.0/16', '224.0.0.0/4', '255.255.255.255') + ($ServerIp ? @("$ServerIp/32") : @()) + $directIp
        ProxySites        = $proxy
        ProxyIp           = $proxyIpList
        BlockSites        = @()
        BlockIp           = @()
        # AsIs: домены не резолвятся локально → нет DNS-утечки для того, что идёт через VPN
        DomainStrategy    = 'AsIs'
        # FakeDNS пробовали 30.10.2026 для режима B — в Happ 4.6.1 не помог и сломал прямые сайты.
        FakeDNS           = 'false'
        UseChunkFiles     = 'true'
    }
}

$ruDirectPath = Join-Path $root 'common\ru-direct-domains.txt'
$ruExtraSites = if (Test-Path -LiteralPath $ruDirectPath) {
    @(Get-Content $ruDirectPath -Encoding utf8 |
        ForEach-Object { ($_ -replace '#.*$', '').Trim() } | Where-Object { $_ } | Select-Object -Unique |
        ForEach-Object { "domain:$_" })
} else { @() }
$ruDirectSites = @('geosite:category-ru', 'domain:ru', 'domain:su', 'domain:xn--p1ai') + $ruExtraSites | Select-Object -Unique
$ruDirectIp = @('geoip:ru')
if ($overlay) {
    $ruDirectSites = Merge-UniqueInsensitive $ruDirectSites $overlay.directSites
    $ruDirectIp = Merge-UniqueInsensitive $ruDirectIp $overlay.directIp
}

$profiles = @{
    'happ-mode-A-full' = New-HappProfile 'Всё через VPN' $true @()
    'happ-mode-B-ai'   = New-HappProfile 'Только ИИ' $false $proxySites -proxyIpList $proxyIp
    # Режим C: всё через VPN, кроме российских сайтов (банки, Госуслуги, MAX, Яндекс, Ozon, WB видят российский IP).
    # ИИ, трекеры и сервисы выше — через VPN (RouteOrder: proxy проверяется раньше direct).
    # Торренты: qBittorrent привязан к Ethernet, а сервер режет bittorrent.
    'happ-mode-C-noru' = New-HappProfile 'Всё кроме РФ' $true $proxySites `
        $ruDirectSites $ruDirectIp $proxyIp
}
foreach ($k in $profiles.Keys) {
    $json = $profiles[$k] | ConvertTo-Json -Depth 5
    Set-Content -Path (Join-Path $out "$k.json") -Value $json -Encoding utf8NoBOM
    $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($profiles[$k] | ConvertTo-Json -Depth 5 -Compress)))
    Set-Content -Path (Join-Path $out "$k.deeplink.txt") -Value "happ://routing/onadd/$b64" -Encoding ascii -NoNewline
    # INCY понимает тот же JSON (поля Happ) — отличается только схема ссылки (docs.incy.cc/en/routing)
    Set-Content -Path (Join-Path $out "$k.incy.txt") -Value "incy://routing/onadd/$b64" -Encoding ascii -NoNewline
}

# v2rayN (Windows) и v2rayNG (Android): набор правил для режима B
$rules = @(
    [ordered]@{ remarks = 'LAN direct'; outboundTag = 'direct'; ip = @('geoip:private'); enabled = $true }
    [ordered]@{ remarks = 'AI via VPN'; outboundTag = 'proxy'; domain = $proxySites; enabled = $true }
    [ordered]@{ remarks = 'Telegram IP via VPN'; outboundTag = 'proxy'; ip = $proxyIp; enabled = $true }
    [ordered]@{ remarks = 'Everything else direct'; outboundTag = 'direct'; port = '0-65535'; enabled = $true }
)
Set-Content -Path (Join-Path $out 'v2rayN-v2rayNG-mode-B-rules.json') -Value ($rules | ConvertTo-Json -Depth 5) -Encoding utf8NoBOM

Write-Host "Готово: $out" -ForegroundColor Green
Get-ChildItem $out | Format-Table Name, Length -AutoSize
Write-Host "Импорт в Happ: откройте файл *.deeplink.txt, скопируйте строку и вставьте в Happ (+ → Вставить из буфера)" -ForegroundColor DarkGray
Write-Host "или нажмите на ссылку happ://... — Windows откроет Happ и добавит профиль." -ForegroundColor DarkGray
