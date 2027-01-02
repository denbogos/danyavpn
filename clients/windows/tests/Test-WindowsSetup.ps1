#Requires -Version 7
<#
.SYNOPSIS
  Изолированные автотесты автономного установщика DanyaVPN-Setup и Portable-архива.
  Не трогает боевую папку C:\Users\denbogos\DanyaVPN, задачу Планировщика и ярлыки.
#>
param(
    [string]$Version = '',
    [string]$DistDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist'),
    [ValidateSet('personal','public')][string]$Flavor = 'personal'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$isPublic = ($Flavor -eq 'public')
$flavorSuffix = if ($isPublic) { '-public' } else { '' }
$winDir = Split-Path -Parent $PSScriptRoot
$clientsDir = Split-Path -Parent $winDir
$csproj = Join-Path $winDir 'DanyaVPN.App\DanyaVPN.csproj'
if (-not $Version) {
    [xml]$xml = Get-Content -LiteralPath $csproj -Raw -Encoding utf8
    $Version = [string]$xml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}

$setupExe = Join-Path $DistDir "DanyaVPN-Setup-$Version$flavorSuffix.exe"
$portableZip = Join-Path $DistDir "DanyaVPN-Portable-$Version$flavorSuffix-win-x64.zip"
$privateNeedles = [System.Collections.Generic.List[string]]::new()
foreach ($ip in '82.47.160.127', '185.45.192.80', '37.202.220.101', '127.0.0.1:8088', '127.0.0.1:8090') { $privateNeedles.Add($ip) }
$localCfg = Join-Path $clientsDir 'personal.local.json'
if ($isPublic -and (Test-Path -LiteralPath $localCfg -PathType Leaf)) {
    $cfgObj = Get-Content -LiteralPath $localCfg -Raw -Encoding utf8 | ConvertFrom-Json
    foreach ($prop in $cfgObj.PSObject.Properties) {
        if ($prop.Value -is [string] -and $prop.Value.Length -ge 6) {
            $privateNeedles.Add($prop.Value)
        }
    }
}
$tmp = Join-Path $env:TEMP ("danyavpn-setup-test-" + [Guid]::NewGuid().ToString('N'))
$installDir = Join-Path $tmp 'install'
$passed = 0
$failed = 0

function Check([string]$Name, [scriptblock]$Body) {
    try {
        $detail = & $Body
        $script:passed++
        Write-Host ("[PASS] {0}{1}" -f $Name, $(if ($detail) { " — $detail" } else { '' })) -ForegroundColor Green
    } catch {
        $script:failed++
        Write-Host ("[FAIL] {0} — {1}" -f $Name, $_.Exception.Message) -ForegroundColor Red
    }
}

Write-Host "=== Автотесты дистрибутивов DanyaVPN $Version [$Flavor] ===" -ForegroundColor Cyan
New-Item -ItemType Directory -Path $tmp -Force | Out-Null
if (Test-Path -LiteralPath $setupExe -PathType Leaf) {
    $setupCopy = Join-Path $tmp (Split-Path -Leaf $setupExe)
    Copy-Item -LiteralPath $setupExe -Destination $setupCopy -Force
    $setupExe = $setupCopy
}

try {
    $ov = $null
    # 1. Overlay & размер
    Check '1. PE-overlay и размеры Setup' {
        if (-not (Test-Path -LiteralPath $setupExe -PathType Leaf)) { throw "Нет файла $setupExe" }
        $fs = [System.IO.File]::OpenRead($setupExe)
        try {
            $fs.Seek($fs.Length - 48, [System.IO.SeekOrigin]::Begin) | Out-Null
            $br = New-Object System.IO.BinaryReader($fs)
            $stubSize = $br.ReadInt64()
            $payloadOffset = $br.ReadInt64()
            $payloadLength = $br.ReadInt64()
            $wvOffset = $br.ReadInt64()
            $wvLength = $br.ReadInt64()
            $magic = [System.Text.Encoding]::ASCII.GetString($br.ReadBytes(8))
            if ($magic -ne 'DVPNOVL1') { throw "Неверная сигнатура overlay: $magic" }
            if ($stubSize -ge 500KB) { throw "Слишком большой стаб: $stubSize байт" }
            if ($payloadLength -le 50MB) { throw "Слишком маленький payload: $payloadLength байт" }
            if ($wvOffset -ne 0 -or $wvLength -ne 0) { throw "Ожидалась сборка без WebView2, но wvOffset=$wvOffset, wvLength=$wvLength" }
            $script:ov = [pscustomobject]@{
                StubSize = $stubSize; PayloadOffset = $payloadOffset; PayloadLength = $payloadLength
                WvOffset = $wvOffset; WvLength = $wvLength; TotalSize = $fs.Length
            }
            "stub=$([math]::Round($stubSize/1KB,1)) КБ, payload=$([math]::Round($payloadLength/1MB,1)) МБ, итого=$([math]::Round($fs.Length/1MB,1)) МБ"
        } finally {
            $fs.Dispose()
        }
    }

    # 2. Отсутствие секретов в payload.zip внутри Setup
    Check '2. Отсутствие секретов в payload.zip' {
        $extractedZip = Join-Path $tmp 'payload.zip'
        $src = [System.IO.File]::OpenRead($setupExe)
        $dst = [System.IO.File]::Create($extractedZip)
        try {
            $src.Seek($script:ov.PayloadOffset, [System.IO.SeekOrigin]::Begin) | Out-Null
            $buf = New-Object byte[] (1024 * 256)
            [int64]$rem = $script:ov.PayloadLength
            while ($rem -gt 0) {
                $r = $src.Read($buf, 0, [int][Math]::Min($buf.Length, $rem))
                if ($r -le 0) { throw 'Конец файла при чтении payload' }
                $dst.Write($buf, 0, $r)
                $rem -= $r
            }
        } finally {
            $dst.Dispose(); $src.Dispose()
        }
        $z = [System.IO.Compression.ZipFile]::OpenRead($extractedZip)
        try {
            $forbidden = @('settings.json','config.json','xray.log','runtime-diag-snapshot.json')
            $secretRx = '(?i)(vless|trojan|hy2|hysteria2)://[^\s"''<>]+@|(vmess|ss)://[A-Za-z0-9+/_=%:@.-]{8,}|82\.47\.160\.127|185\.45\.192\.80|185\.198\.58\.53|37\.202\.220\.101|127\.0\.0\.1:8088|127\.0\.0\.1:8090'
            $hasLicense = $false
            foreach ($e in $z.Entries) {
                $norm = $e.FullName -replace '\\','/'
                if ($norm -eq 'LICENSE') { $hasLicense = $true }
                if ($norm -like 'wwwroot/*' -or $norm -like '*WebView*') {
                    throw "Запрещённый файл WebView/wwwroot в payload: $($e.FullName)"
                }
                if ($forbidden -contains $e.FullName -or $forbidden -contains $e.Name) {
                    throw "Запрещённый файл в payload: $($e.FullName)"
                }
                if ($e.Name -match '\.(json|txt|html|js|css|cmd|ps1|yml|yaml)$') {
                    $sr = New-Object System.IO.StreamReader($e.Open())
                    try {
                        $txt = $sr.ReadToEnd()
                        if ($txt -match $secretRx) { throw "Найден секрет/IP в $($e.FullName)" }
                        if ($isPublic) {
                            foreach ($needle in $privateNeedles) {
                                if ($txt.Contains($needle, [StringComparison]::OrdinalIgnoreCase)) {
                                    throw "Найдено совпадение с личными данными в $($e.FullName)"
                                }
                            }
                        }
                    } finally { $sr.Dispose() }
                } elseif ($isPublic -and $norm -eq 'DanyaVPN.dll') {
                    $ms = [System.IO.MemoryStream]::new()
                    $st = $e.Open()
                    try { $st.CopyTo($ms) } finally { $st.Dispose(); $ms.Dispose() }
                    $bytes = $ms.ToArray()
                    $u8 = [Text.Encoding]::UTF8.GetString($bytes)
                    $u16 = [Text.Encoding]::Unicode.GetString($bytes)
                    foreach ($needle in $privateNeedles) {
                        if ($u8.Contains($needle, [StringComparison]::OrdinalIgnoreCase) -or
                            $u16.Contains($needle, [StringComparison]::OrdinalIgnoreCase)) {
                            throw 'Найдено совпадение с личными данными в DanyaVPN.dll'
                        }
                    }
                }
            }
            if ($isPublic -and -not $hasLicense) { throw 'Отсутствует файл LICENSE (GPLv3) в payload' }
            "$($z.Entries.Count) файлов, чисто"
        } finally { $z.Dispose() }
    }

    # 3. Состав Avalonia UI и профилей в payload.zip (без WebView2)
    Check '3. Состав Avalonia UI и отсутствие WebView2 в payload.zip' {
        if ($script:ov.WvLength -ne 0) { throw "wvLength=$($script:ov.WvLength)" }
        $extractedZip = Join-Path $tmp 'payload.zip'
        $z = [System.IO.Compression.ZipFile]::OpenRead($extractedZip)
        try {
            $names = $z.Entries | ForEach-Object { $_.FullName -replace '\\','/' }
            $bad = $names | Where-Object { $_ -like 'wwwroot/*' -or $_ -like '*WebView*' }
            if ($bad) { throw "Найдены остатки WebView2: $($bad -join ', ')" }
            $required = @(
                'Avalonia.Desktop.dll','Avalonia.Win32.dll','Avalonia.Skia.dll',
                'SkiaSharp.dll','libSkiaSharp.dll','libHarfBuzzSharp.dll','av_libglesv2.dll',
                'profiles/routing-overlay.json'
            )
            foreach ($req in $required) {
                if ($names -notcontains $req) { throw "Отсутствует $req в payload.zip" }
            }
            "Avalonia/Skia/routing-overlay OK, WebView2 отсутствует"
        } finally { $z.Dispose() }
    }

    # 4. GUI установщика (--test-gui, проверка выхода за границы контролов)
    Check '4. GUI установщика (--test-gui и границы контролов)' {
        $p = Start-Process -FilePath $setupExe -ArgumentList '--test-gui' -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "ExitCode=$($p.ExitCode)" }
        'ExitCode=0'
    }

    # 5. Тихая установка с тестовой ссылкой
    $testLink = 'vless://00000000-0000-0000-0000-000000000000@example.com:443?encryption=none&security=reality&type=xhttp#Test%20Server'
    Check '5. Тихая установка с тестовой ссылкой' {
        $p = Start-Process -FilePath $setupExe -ArgumentList "--silent --dir `"$installDir`" --no-task --no-shortcuts --no-launch --link `"$testLink`"" -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "ExitCode=$($p.ExitCode)" }
        $mustExist = @(
            'DanyaVPN.exe','Uninstall-DanyaVPN.exe','settings.json',
            'core\xray.exe','core\wintun.dll','core\geoip.dat','core\geosite.dat',
            'profiles\happ-mode-C-noru.json','profiles\routing-overlay.json',
            'Avalonia.Desktop.dll','libSkiaSharp.dll'
        )
        foreach ($rel in $mustExist) {
            if (-not (Test-Path -LiteralPath (Join-Path $installDir $rel) -PathType Leaf)) {
                throw "Отсутствует $rel"
            }
        }
        if (Test-Path -LiteralPath (Join-Path $installDir 'wwwroot')) { throw 'Обнаружена папка wwwroot после установки' }
        $wvLeft = Get-ChildItem -LiteralPath $installDir -Recurse -File -Filter '*WebView*'
        if ($wvLeft) { throw "Обнаружен файл WebView после установки: $($wvLeft[0].FullName)" }
        $uninstSize = (Get-Item -LiteralPath (Join-Path $installDir 'Uninstall-DanyaVPN.exe')).Length
        if ($uninstSize -ge 500KB) { throw "Деинсталлятор слишком большой: $uninstSize байт" }
        $s = Get-Content -LiteralPath (Join-Path $installDir 'settings.json') -Raw | ConvertFrom-Json
        if ($s.Mode -ne 'noru') { throw "Mode=$($s.Mode)" }
        if (-not $s.KillSwitch -or -not $s.BlockIpv6 -or -not $s.WasConnected) {
            throw "Неверные флаги settings.json"
        }
        if ($s.Servers.Count -ne 1 -or $s.Servers[0].Name -ne 'Test Server' -or $s.Selected -ne $testLink) {
            throw "Неверная запись сервера в settings.json"
        }
        "Uninstall=$([math]::Round($uninstSize/1KB,1)) КБ, settings.json OK"
    }

    # 6. Защита существующего settings.json и очистка остатков WebView2 при повторной установке
    Check '6. Повторная установка сохраняет settings.json и чистит WebView2' {
        $sp = Join-Path $installDir 'settings.json'
        $s = Get-Content -LiteralPath $sp -Raw | ConvertFrom-Json
        $s.Mode = 'ai'
        $s | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $sp -Encoding utf8NoBOM
        $legacyPaths = @(
            'wwwroot\index.html',
            'webview\dummy.dat',
            'Microsoft.Web.WebView2.Core.dll',
            'WebView2Loader.dll',
            'runtimes\win-x64\native\WebView2Loader.dll'
        )
        foreach ($lp in $legacyPaths) {
            $full = Join-Path $installDir $lp
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $full) | Out-Null
            Set-Content -LiteralPath $full -Value 'legacy' -Encoding ascii
        }
        $p = Start-Process -FilePath $setupExe -ArgumentList "--silent --dir `"$installDir`" --no-task --no-shortcuts --no-launch" -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "ExitCode=$($p.ExitCode)" }
        $s2 = Get-Content -LiteralPath $sp -Raw | ConvertFrom-Json
        if ($s2.Mode -ne 'ai') { throw "Mode перезаписан на $($s2.Mode)" }
        if (-not (Test-Path -LiteralPath (Join-Path $installDir 'core\xray.exe') -PathType Leaf)) {
            throw 'Отсутствует core\xray.exe после повторной установки'
        }
        foreach ($lp in $legacyPaths) {
            if (Test-Path -LiteralPath (Join-Path $installDir $lp)) { throw "Остаток WebView2 не удалён: $lp" }
        }
        if (Test-Path -LiteralPath (Join-Path $installDir 'wwwroot')) { throw 'Папка wwwroot не удалена' }
        if (Test-Path -LiteralPath (Join-Path $installDir 'webview')) { throw 'Папка webview не удалена' }
        'Mode=ai и core сохранены, 5 остатков WebView2 удалены'
    }

    # 7. Реальный запуск Avalonia UI (--test 10899 --shot)
    Check '7. Запуск Avalonia UI (--test 10899 --shot)' {
        $shot = Join-Path $tmp 'ui.png'
        $exe = Join-Path $installDir 'DanyaVPN.exe'
        $p = Start-Process -FilePath $exe -WorkingDirectory $installDir -ArgumentList "--test 10899 --shot `"$shot`"" -PassThru
        try {
            $deadline = (Get-Date).AddSeconds(25)
            while ((Get-Date) -lt $deadline) {
                if ($p.HasExited) { throw "Процесс преждевременно завершился (ExitCode=$($p.ExitCode))" }
                if ((Test-Path -LiteralPath $shot) -and (Get-Item -LiteralPath $shot).Length -gt 10KB) { break }
                Start-Sleep -Milliseconds 400
            }
            if (-not (Test-Path -LiteralPath $shot) -or (Get-Item -LiteralPath $shot).Length -le 10KB) {
                throw 'Скриншот ui.png не создан или слишком мал'
            }
            $p.Refresh()
            $title = $p.MainWindowTitle
            if ($title -like '*простой*') { throw "Открылся простой режим: '$title'" }
            $sz = [math]::Round((Get-Item -LiteralPath $shot).Length / 1KB, 1)
            "Title='$title', ui.png=$sz КБ"
        } finally {
            if (-not $p.HasExited) {
                try { $p.Kill($true); $p.WaitForExit(4000) | Out-Null } catch { }
            }
            Start-Sleep -Milliseconds 800
        }
    }

    # 8. Чистая деинсталляция
    Check '8. Чистая деинсталляция через Uninstall-DanyaVPN.exe' {
        $uninst = Join-Path $installDir 'Uninstall-DanyaVPN.exe'
        $p = Start-Process -FilePath $uninst -ArgumentList "--uninstall --silent --dir `"$installDir`" --no-task --no-shortcuts" -Wait -PassThru
        if ($p.ExitCode -ne 0) { throw "ExitCode=$($p.ExitCode)" }
        $deadline = (Get-Date).AddSeconds(8)
        while ((Test-Path -LiteralPath $installDir) -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 300
        }
        if (Test-Path -LiteralPath $installDir) { throw "Папка $installDir не удалена" }
        'папка полностью удалена'
    }

    # 9. Portable-архив
    Check '9. Portable-архив (структура и отсутствие секретов)' {
        if (-not (Test-Path -LiteralPath $portableZip -PathType Leaf)) { throw "Нет файла $portableZip" }
        $z = [System.IO.Compression.ZipFile]::OpenRead($portableZip)
        try {
            $names = $z.Entries | ForEach-Object { $_.FullName -replace '\\','/' }
            foreach ($req in 'DanyaVPN/DanyaVPN.exe','DanyaVPN/settings.json','DanyaVPN/README.txt','DanyaVPN/Включить-автозапуск.cmd','DanyaVPN/Avalonia.Desktop.dll','DanyaVPN/libSkiaSharp.dll','DanyaVPN/profiles/routing-overlay.json') {
                if ($names -notcontains $req) { throw "Нет $req в Portable" }
            }
            $badPortable = $names | Where-Object { $_ -like 'DanyaVPN/wwwroot/*' -or $_ -like '*WebView*' }
            if ($badPortable) { throw "Найдены остатки WebView2 в Portable: $($badPortable -join ', ')" }
            if ($isPublic -and ($names -notcontains 'DanyaVPN/LICENSE')) { throw 'Нет DanyaVPN/LICENSE в Portable' }
            $secretRx = '(?i)(vless|trojan|hy2|hysteria2)://[^\s"''<>]+@|(vmess|ss)://[A-Za-z0-9+/_=%:@.-]{8,}|82\.47\.160\.127|185\.45\.192\.80|185\.198\.58\.53|37\.202\.220\.101|127\.0\.0\.1:8088|127\.0\.0\.1:8090'
            $autostartChecked = $false
            foreach ($e in $z.Entries) {
                $norm = $e.FullName -replace '\\','/'
                if ($e.Name -match '\.(json|txt|html|js|css|cmd|ps1|yml|yaml)$') {
                    $sr = New-Object System.IO.StreamReader($e.Open())
                    try {
                        $txt = $sr.ReadToEnd()
                        if ($txt -match $secretRx) { throw "Найден секрет/IP в $($e.FullName)" }
                        if ($isPublic) {
                            foreach ($needle in $privateNeedles) {
                                if ($txt.Contains($needle, [StringComparison]::OrdinalIgnoreCase)) {
                                    throw "Найдено совпадение с личными данными в $($e.FullName)"
                                }
                            }
                        }
                        if ($norm -eq 'DanyaVPN/Включить-автозапуск.cmd') {
                            $mEnc = [regex]::Match($txt, '-EncodedCommand\s+([A-Za-z0-9+/=]+)')
                            if (-not $mEnc.Success) { throw 'Включить-автозапуск.cmd не использует -EncodedCommand' }
                            $psCode = [Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($mEnc.Groups[1].Value))
                            $parseErrs = $null
                            [void][System.Management.Automation.Language.Parser]::ParseInput($psCode, [ref]$null, [ref]$parseErrs)
                            if ($parseErrs.Count -gt 0) { throw "Синтаксическая ошибка в Включить-автозапуск.cmd: $($parseErrs[0].Message)" }
                            foreach ($must in '<ExecutionTimeLimit>PT0S</ExecutionTimeLimit>', '<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>', 'SecurityElement', 'schtasks.exe') {
                                if (-not $psCode.Contains($must)) { throw "Включить-автозапуск.cmd не содержит $must" }
                            }
                            if ($psCode.Contains('`r`n')) { throw 'Включить-автозапуск.cmd содержит буквальный `r`n' }
                            $autostartChecked = $true
                        }
                    } finally { $sr.Dispose() }
                } elseif ($isPublic -and $norm -eq 'DanyaVPN/DanyaVPN.dll') {
                    $ms = [System.IO.MemoryStream]::new()
                    $st = $e.Open()
                    try { $st.CopyTo($ms) } finally { $st.Dispose(); $ms.Dispose() }
                    $bytes = $ms.ToArray()
                    $u8 = [Text.Encoding]::UTF8.GetString($bytes)
                    $u16 = [Text.Encoding]::Unicode.GetString($bytes)
                    foreach ($needle in $privateNeedles) {
                        if ($u8.Contains($needle, [StringComparison]::OrdinalIgnoreCase) -or
                            $u16.Contains($needle, [StringComparison]::OrdinalIgnoreCase)) {
                            throw 'Найдено совпадение с личными данными в DanyaVPN/DanyaVPN.dll'
                        }
                    }
                }
            }
            if (-not $autostartChecked) { throw 'Не проверен DanyaVPN/Включить-автозапуск.cmd' }
            "$([math]::Round((Get-Item -LiteralPath $portableZip).Length/1MB,1)) МБ, чисто, автозапуск AST OK"
        } finally { $z.Dispose() }
    }
}
finally {
    if (Test-Path -LiteralPath $tmp) {
        Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host "`nИтог: $passed пройдено, $failed провалено." -ForegroundColor $(if ($failed -eq 0) { 'Green' } else { 'Red' })
if ($failed -gt 0) { exit 1 }
