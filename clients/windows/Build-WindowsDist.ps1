#Requires -Version 7
<#
.SYNOPSIS
  Собирает чистые (без секретов и личных ссылок) дистрибутивы DanyaVPN для Windows x64:
   - DanyaVPN-Setup-<версия>.exe       — автономный установщик (.NET Framework 4.8 stub + payload + офлайн WebView2)
   - DanyaVPN-Portable-<версия>-win-x64.zip — self-contained Portable-версия
.PARAMETER Core
  Папка с xray.exe, wintun.dll, xray.version, LICENSE, LICENSE-Wintun и базами geoip/geosite.
.PARAMETER OutDir
  Каталог вывода готовых файлов (по умолчанию clients\windows\dist).
.PARAMETER WebView2Installer
  Путь к официальному офлайн-установщику MicrosoftEdgeWebView2RuntimeInstallerX64.exe.
.PARAMETER NoOfflineWebView2
  Собрать лёгкий установщик без встраивания офлайн WebView2 Runtime.
.PARAMETER CopyToApps
  Скопировать готовые файлы в $env:USERPROFILE\DanyaVPN\dist (существующие не удаляются).
#>
param(
    [string]$Core = "$env:USERPROFILE\DanyaVPN\core",
    [string]$OutDir = "$PSScriptRoot\dist",
    [string]$WebView2Installer = '',
    [switch]$NoOfflineWebView2,
    [ValidateSet('personal','public')][string]$Flavor = 'personal',
    [string]$GithubRepo = 'denbogos/danyavpn',
    [switch]$CopyToApps
)

$ErrorActionPreference = 'Stop'
$isPublic = ($Flavor -eq 'public')
$flavorSuffix = if ($isPublic) { '-public' } else { '' }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$winDir = $PSScriptRoot
$clientsDir = Split-Path -Parent $winDir
$appDir = Join-Path $winDir 'DanyaVPN.App'
$appCsproj = Join-Path $appDir 'DanyaVPN.csproj'
$setupDir = Join-Path $winDir 'DanyaVPN.Setup'
$setupProgramCs = Join-Path $setupDir 'Program.cs'
$setupVersionCs = Join-Path $setupDir 'VersionInfo.cs'
$setupManifest = Join-Path $setupDir 'app.manifest'
$appIcon = Join-Path $appDir 'app.ico'
$cscPath = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

. (Join-Path $clientsDir 'Geo-Assets.ps1')
$geoDir = Get-DanyaGeoDir $Core

# 1. Проверки исходных файлов
$profileDir = Join-Path $clientsDir 'generated'
foreach ($m in 'A-full', 'B-ai', 'C-noru') {
    $pf = Join-Path $profileDir "happ-mode-$m.json"
    if (-not (Test-Path -LiteralPath $pf -PathType Leaf)) {
        throw "Нет профиля $pf. Сначала запустите clients\Build-Routing.ps1."
    }
}
foreach ($cf in 'xray.exe', 'wintun.dll', 'xray.version', 'LICENSE', 'LICENSE-Wintun') {
    $cp = Join-Path $Core $cf
    if (-not (Test-Path -LiteralPath $cp -PathType Leaf)) { throw "Нет файла ядра: $cp" }
}
foreach ($gf in 'geoip.dat', 'geosite.dat') {
    $gp = Join-Path $geoDir $gf
    if (-not (Test-Path -LiteralPath $gp -PathType Leaf)) { throw "Нет гео-базы: $gp" }
}
if (-not (Test-Path -LiteralPath $cscPath -PathType Leaf)) {
    throw "Не найден компилятор .NET Framework 4.8: $cscPath"
}

# 1b. Поиск и проверка подписи офлайн-установщика WebView2
$wv2Path = ''
if (-not $NoOfflineWebView2) {
    if ($WebView2Installer) {
        if (-not (Test-Path -LiteralPath $WebView2Installer -PathType Leaf)) {
            throw "Не найден указанный установщик WebView2: $WebView2Installer"
        }
        $wv2Path = (Resolve-Path -LiteralPath $WebView2Installer).Path
    } else {
        $candidates = @(
            "$env:USERPROFILE\DanyaVPN\redist\MicrosoftEdgeWebView2RuntimeInstallerX64.exe",
            "$env:USERPROFILE\Downloads\MicrosoftEdgeWebView2RuntimeInstallerX64.exe"
        )
        foreach ($cand in $candidates) {
            if (Test-Path -LiteralPath $cand -PathType Leaf) {
                $wv2Path = $cand
                break
            }
        }
        if (-not $wv2Path) {
            throw "Офлайн-установщик MicrosoftEdgeWebView2RuntimeInstallerX64.exe не найден в redist\ или Downloads\. Укажите -WebView2Installer или -NoOfflineWebView2."
        }
    }
    $sig = Get-AuthenticodeSignature -LiteralPath $wv2Path
    if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike '*Microsoft Corporation*') {
        throw "Невалидная цифровая подпись WebView2 ($wv2Path): $($sig.Status) / $($sig.SignerCertificate.Subject)"
    }
    Write-Host ("Офлайн WebView2: {0} ({1:N1} МБ, подпись Microsoft OK)" -f $wv2Path, ((Get-Item -LiteralPath $wv2Path).Length / 1MB)) -ForegroundColor DarkCyan
}

# 2. Версия из DanyaVPN.csproj
[xml]$csprojXml = Get-Content -LiteralPath $appCsproj -Raw -Encoding utf8
$ver = [string]$csprojXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $ver) { throw "Не удалось прочитать <Version> из $appCsproj" }
Write-Host "Сборка дистрибутивов DanyaVPN $ver [$Flavor] (win-x64, self-contained)" -ForegroundColor Cyan

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$staging = Join-Path $env:TEMP ("danyavpn-dist-" + [Guid]::NewGuid().ToString('N'))
$appStage = Join-Path $staging 'app'
$portableRoot = Join-Path $staging 'portable'
$portableApp = Join-Path $portableRoot 'DanyaVPN'
$payloadZip = Join-Path $staging 'payload.zip'
$stubExe = Join-Path $staging 'DanyaVPN-Setup-stub.exe'

$defaultSettings = @'
{
  "Mode": "noru",
  "BlockIpv6": true,
  "KillSwitch": true,
  "Theme": "auto",
  "AutoUpdates": true,
  "WasConnected": false
}
'@

$wv2Hint = if ($NoOfflineWebView2) {
@"
Если интерфейс не открывается (редко на старых сборках Windows 10), установите Microsoft Edge WebView2 Runtime:
https://developer.microsoft.com/microsoft-edge/webview2/
"@
} else {
@"
Если интерфейс не открывается (редко на старых сборках Windows 10), используйте DanyaVPN-Setup-$ver$flavorSuffix.exe
(он содержит офлайн-установщик Microsoft Edge WebView2 Runtime) или установите WebView2 вручную:
https://developer.microsoft.com/microsoft-edge/webview2/
"@
}

$readmeText = if ($isPublic) {
@"
DanyaVPN $ver (public) — Portable-версия для Windows x64
=========================================================

1. Распакуйте весь архив в отдельную папку (например, D:\DanyaVPN или в «Документы»).
2. Запустите DanyaVPN.exe.
3. Нажмите «Добавить» → вставьте ссылку/подписку из буфера (VLESS, VMess, Trojan, Shadowsocks, Clash/Mihomo YAML) или импортируйте файл.
4. Нажмите большую кнопку питания — VPN подключится.

Защита уже включена по умолчанию:
- Режим: «Всё кроме РФ» (российские сайты и банки идут напрямую, остальное и ИИ — через VPN)
- Kill Switch: включён (при обрыве трафик не утечёт мимо VPN)
- Блокировка IPv6: включена
- Базы маршрутизации RU: runetfreedom (тихое автообновление и ручное обновление в «Настройки»)

Автозапуск при включении ПК:
- Вариант 1: в приложении откройте «Настройки» → включите «Запуск вместе с Windows».
- Вариант 2: запустите от имени администратора файл «Включить-автозапуск.cmd».

$wv2Hint

Лицензия: GNU General Public License v3.0 (см. файл LICENSE).
Обновления: GitHub Releases ($GithubRepo) с проверкой SHA256SUMS.txt.
"@
} else {
@"
DanyaVPN $ver — Portable-версия для Windows x64
================================================

1. Распакуйте весь архив в отдельную папку (например, D:\DanyaVPN или в «Документы»).
2. Запустите DanyaVPN.exe.
3. Нажмите «Добавить» → «Вставить из буфера», вставьте вашу личную ссылку (из Telegram).
4. Нажмите большую кнопку питания — VPN подключится.

Защита уже включена по умолчанию:
- Режим: «Всё кроме РФ» (российские сайты и банки идут напрямую, остальное и ИИ — через VPN)
- Kill Switch: включён (при обрыве трафик не утечёт мимо VPN)
- Блокировка IPv6: включена

Автозапуск при включении ПК:
- Вариант 1: в приложении откройте «Настройки» → включите «Запуск вместе с Windows».
- Вариант 2: запустите от имени администратора файл «Включить-автозапуск.cmd».

$wv2Hint
"@
}

$autostartCmd = @'
@echo off
chcp 65001 >nul
echo Настройка автозапуска DanyaVPN при входе в Windows...
schtasks /Create /TN "DanyaVPN" /TR "\"%~dp0DanyaVPN.exe\" --autostart" /SC ONLOGON /RL HIGHEST /F
if %errorlevel% equ 0 (
    echo Готово! DanyaVPN будет запускаться автоматически при входе в Windows (без окна UAC).
) else (
    echo Ошибка: запустите этот файл правой кнопкой -> «Запуск от имени администратора».
)
pause
'@

function Write-OverlayInstaller {
    param(
        [string]$StubPath,
        [string]$PayloadPath,
        [string]$WebViewPath,
        [string]$OutputPath
    )
    $tmpOut = "$OutputPath.tmp"
    $buf = New-Object byte[] (1024 * 256)
    function Copy-FileToStream([string]$Path, [System.IO.Stream]$Dst) {
        $fs = [System.IO.File]::OpenRead($Path)
        try {
            while (($read = $fs.Read($buf, 0, $buf.Length)) -gt 0) {
                $Dst.Write($buf, 0, $read)
            }
        } finally {
            $fs.Dispose()
        }
    }

    $outFs = [System.IO.File]::Create($tmpOut)
    try {
        [int64]$stubSize = (Get-Item -LiteralPath $StubPath).Length
        Copy-FileToStream $StubPath $outFs

        [int64]$payloadOffset = $outFs.Position
        [int64]$payloadLength = (Get-Item -LiteralPath $PayloadPath).Length
        Copy-FileToStream $PayloadPath $outFs

        [int64]$wvOffset = 0
        [int64]$wvLength = 0
        if ($WebViewPath) {
            $wvOffset = $outFs.Position
            $wvLength = (Get-Item -LiteralPath $WebViewPath).Length
            Copy-FileToStream $WebViewPath $outFs
        }

        $bw = New-Object System.IO.BinaryWriter($outFs, [System.Text.Encoding]::ASCII, $true)
        try {
            $bw.Write($stubSize)
            $bw.Write($payloadOffset)
            $bw.Write($payloadLength)
            $bw.Write($wvOffset)
            $bw.Write($wvLength)
            $bw.Write([System.Text.Encoding]::ASCII.GetBytes('DVPNOVL1'))
        } finally {
            $bw.Dispose()
        }
    } finally {
        $outFs.Dispose()
    }
    Move-Item -LiteralPath $tmpOut -Destination $OutputPath -Force
}

try {
    New-Item -ItemType Directory -Force -Path $appStage, $portableApp | Out-Null

    # 3. Publish DanyaVPN.App (self-contained .NET 8, использует системный WebView2 Runtime)
    Write-Host "1/4 Публикация DanyaVPN.App [$Flavor] (self-contained win-x64)..." -ForegroundColor Yellow
    & dotnet publish $appCsproj -c Release -r win-x64 --self-contained true `
        -p:DanyaFlavor=$Flavor -p:DanyaGithubRepo=$GithubRepo `
        -p:DebugType=none -p:DebugSymbols=false -o $appStage --nologo -v minimal
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish DanyaVPN.App завершился с ошибкой.' }

    Get-ChildItem -LiteralPath $appStage -Recurse -File |
        Where-Object { $_.Extension -in '.xml', '.pdb' -or $_.Name -eq 'createdump.exe' } |
        Remove-Item -Force

    # Лицензия проекта (GPLv3) в корень пакета (не путать с core\LICENSE от Xray)
    $repoLicense = Join-Path (Split-Path -Parent $clientsDir) 'LICENSE'
    if (Test-Path -LiteralPath $repoLicense -PathType Leaf) {
        Copy-Item -LiteralPath $repoLicense -Destination (Join-Path $appStage 'LICENSE') -Force
    }

    # 4. Чистый комплект core/
    $coreDst = Join-Path $appStage 'core'
    New-Item -ItemType Directory -Force -Path $coreDst | Out-Null
    foreach ($cf in 'xray.exe', 'wintun.dll', 'xray.version', 'LICENSE', 'LICENSE-Wintun') {
        Copy-Item -LiteralPath (Join-Path $Core $cf) -Destination (Join-Path $coreDst $cf) -Force
    }
    foreach ($gf in 'geoip.dat', 'geosite.dat') {
        Copy-Item -LiteralPath (Join-Path $geoDir $gf) -Destination (Join-Path $coreDst $gf) -Force
    }

    # 5. Проверка отсутствия секретов в $appStage
    $forbiddenFiles = @('settings.json', 'config.json', 'xray.log', 'runtime-diag-snapshot.json')
    foreach ($ff in $forbiddenFiles) {
        if (Test-Path -LiteralPath (Join-Path $appStage $ff)) {
            throw "Обнаружен запрещённый файл в сборке: $ff"
        }
    }
    $textFiles = Get-ChildItem -LiteralPath $appStage -Recurse -File |
        Where-Object { $_.Extension -in '.json', '.txt', '.html', '.js', '.css' }
    $secretRx = '(?i)(vless|vmess|trojan|hy2|hysteria2)://[A-Za-z0-9._~:-]+@|82\.47\.160\.127|185\.45\.192\.80|37\.202\.220\.101|127\.0\.0\.1:8088'
    foreach ($tf in $textFiles) {
        if (Select-String -LiteralPath $tf.FullName -Pattern $secretRx -Quiet) {
            throw "Обнаружены секреты или IP сервера в файле сборки: $($tf.FullName)"
        }
    }
    if ($isPublic) {
        $dllPath = Join-Path $appStage 'DanyaVPN.dll'
        $bcCheck = & pwsh -NoProfile -Command {
            param($p)
            $asm = [System.Reflection.Assembly]::LoadFrom($p)
            $t = $asm.GetType('DanyaVPN.BuildConfig', $true)
            $flags = [System.Reflection.BindingFlags]'Public,NonPublic,Static'
            $vals = [ordered]@{
                Flavor               = [string]$t.GetField('Flavor', $flags).GetRawConstantValue()
                IsPersonal           = [bool]$t.GetField('IsPersonal', $flags).GetRawConstantValue()
                EndpointManifestUrl  = [string]$t.GetField('EndpointManifestUrl', $flags).GetRawConstantValue()
                EndpointPublicKey    = [string]$t.GetField('EndpointPublicKey', $flags).GetRawConstantValue()
                HostkeyRealitySha256 = [string]$t.GetField('HostkeyRealitySha256', $flags).GetRawConstantValue()
                WindowsOtaKey        = [string]$t.GetField('WindowsOtaKey', $flags).GetRawConstantValue()
                WindowsOtaChannel    = [string]$t.GetField('WindowsOtaChannel', $flags).GetRawConstantValue()
            }
            $vals | ConvertTo-Json -Compress
        } -Args $dllPath
        if ($LASTEXITCODE -ne 0) { throw 'Не удалось проверить BuildConfig в DanyaVPN.dll.' }
        $bc = $bcCheck | ConvertFrom-Json
        if ($bc.Flavor -ne 'public' -or $bc.IsPersonal -ne $false -or
            $bc.EndpointManifestUrl -or $bc.EndpointPublicKey -or $bc.HostkeyRealitySha256 -or
            $bc.WindowsOtaKey -or $bc.WindowsOtaChannel) {
            throw 'В публичной сборке DanyaVPN.dll обнаружены непустые личные константы BuildConfig!'
        }

        $needles = [System.Collections.Generic.List[string]]::new()
        $needles.Add('127.0.0.1:8088')
        $localCfg = Join-Path $clientsDir 'personal.local.json'
        if (Test-Path -LiteralPath $localCfg -PathType Leaf) {
            $cfgObj = Get-Content -LiteralPath $localCfg -Raw -Encoding utf8 | ConvertFrom-Json
            foreach ($prop in $cfgObj.PSObject.Properties) {
                if ($prop.Value -is [string] -and $prop.Value.Length -ge 6) {
                    $needles.Add($prop.Value)
                }
            }
        }
        $dllBytes = [IO.File]::ReadAllBytes($dllPath)
        $dllUtf8 = [Text.Encoding]::UTF8.GetString($dllBytes)
        $dllUtf16 = [Text.Encoding]::Unicode.GetString($dllBytes)
        foreach ($needle in $needles) {
            if ($dllUtf8.Contains($needle, [StringComparison]::OrdinalIgnoreCase) -or
                $dllUtf16.Contains($needle, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'В бинарнике публичной сборки DanyaVPN.dll найдено совпадение с личными данными.'
            }
        }
        foreach ($tf in $textFiles) {
            $txt = [IO.File]::ReadAllText($tf.FullName, [Text.Encoding]::UTF8)
            foreach ($needle in $needles) {
                if ($txt.Contains($needle, [StringComparison]::OrdinalIgnoreCase)) {
                    throw "В файле публичной сборки $($tf.Name) найдено совпадение с личными данными."
                }
            }
        }
        Write-Host '  Проверка public BuildConfig и отсутствие личных данных: OK' -ForegroundColor DarkCyan
    }

    # 6. Упаковка payload.zip для установщика
    Write-Host "2/4 Упаковка payload.zip..." -ForegroundColor Yellow
    [IO.Compression.ZipFile]::CreateFromDirectory($appStage, $payloadZip, [IO.Compression.CompressionLevel]::Optimal, $false)

    # 7. Сборка Portable-архива
    Write-Host "3/4 Сборка Portable-архива..." -ForegroundColor Yellow
    Copy-Item -Path (Join-Path $appStage '*') -Destination $portableApp -Recurse -Force
    Set-Content -LiteralPath (Join-Path $portableApp 'settings.json') -Value $defaultSettings -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $portableApp 'README.txt') -Value $readmeText -Encoding utf8NoBOM
    Set-Content -LiteralPath (Join-Path $portableApp 'Включить-автозапуск.cmd') -Value $autostartCmd -Encoding utf8NoBOM

    $portableOut = Join-Path $OutDir "DanyaVPN-Portable-$ver$flavorSuffix-win-x64.zip"
    if (Test-Path -LiteralPath $portableOut) { Remove-Item -LiteralPath $portableOut -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($portableRoot, $portableOut, [IO.Compression.CompressionLevel]::Optimal, $false)

    # 8. Сборка лёгкого .NET Framework 4.8 стаба + PE-overlay (payload.zip + офлайн WebView2)
    Write-Host "4/4 Сборка автономного установщика DanyaVPN-Setup-$ver$flavorSuffix.exe..." -ForegroundColor Yellow
    $versionCode = @"
namespace DanyaVPN.Setup
{
    internal static class BuildInfo
    {
        public const string AppVersion = "$ver";
    }
}
"@
    Set-Content -LiteralPath $setupVersionCs -Value $versionCode -Encoding utf8

    & $cscPath /nologo /target:winexe /platform:x64 /optimize+ `
        "/win32icon:$appIcon" "/win32manifest:$setupManifest" "/out:$stubExe" `
        /reference:System.dll /reference:System.Core.dll /reference:System.Drawing.dll `
        /reference:System.Windows.Forms.dll /reference:System.IO.Compression.dll `
        /reference:System.IO.Compression.FileSystem.dll /reference:Microsoft.CSharp.dll `
        $setupProgramCs $setupVersionCs
    if ($LASTEXITCODE -ne 0) { throw 'csc.exe завершился с ошибкой при сборке стаба установщика.' }

    $setupOut = Join-Path $OutDir "DanyaVPN-Setup-$ver$flavorSuffix.exe"
    Write-OverlayInstaller -StubPath $stubExe -PayloadPath $payloadZip -WebViewPath $wv2Path -OutputPath $setupOut
    try { & icacls $setupOut /setintegritylevel Medium | Out-Null } catch { }

    Write-Host "`nГотово:" -ForegroundColor Green
    Write-Host ("  Stub:     {0:N1} КБ" -f ((Get-Item -LiteralPath $stubExe).Length / 1KB))
    Write-Host ("  Setup:    {0} ({1:N1} МБ)" -f $setupOut, ((Get-Item -LiteralPath $setupOut).Length / 1MB))
    Write-Host ("  Portable: {0} ({1:N1} МБ)" -f $portableOut, ((Get-Item -LiteralPath $portableOut).Length / 1MB))

    if ($CopyToApps) {
        $appsDir = Join-Path (Split-Path -Parent (Split-Path -Parent $clientsDir)) 'DanyaVPN\Приложения'
        New-Item -ItemType Directory -Force -Path $appsDir | Out-Null
        Copy-Item -LiteralPath $setupOut -Destination (Join-Path $appsDir (Split-Path -Leaf $setupOut)) -Force
        try { & icacls (Join-Path $appsDir (Split-Path -Leaf $setupOut)) /setintegritylevel Medium | Out-Null } catch { }
        Copy-Item -LiteralPath $portableOut -Destination (Join-Path $appsDir (Split-Path -Leaf $portableOut)) -Force
        Write-Host "Скопировано в $appsDir" -ForegroundColor Green
    }
}
finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }
}
