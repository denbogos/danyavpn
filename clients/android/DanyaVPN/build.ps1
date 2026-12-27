#Requires -Version 7
<#
.SYNOPSIS
  Собирает DanyaVPN.apk без Gradle: aapt2 → javac → d8 → zipalign → apksigner.
.DESCRIPTION
  Нужно: Android SDK (platforms;android-35, build-tools;35.0.0), JDK.
  Движок: libv2ray.aar (github.com/2dust/AndroidLibXrayLite) — путь в -Aar.
  Данные — в C:\Users\<имя>\DanyaVPN (-Data): android\sdk (Android SDK), android\libv2ray.aar (движок),
  core\geoip.dat и geosite.dat (те же, что у ПК-приложения).
  Ключ подписи: <Data>\android-signing (создаётся при первой сборке; НЕ терять —
  иначе обновление поверх не встанет). Секретов в проекте нет.
.EXAMPLE
  pwsh -File build.ps1 -Out "$env:USERPROFILE\Desktop\Claude\DanyaVPN\Приложения\DanyaVPN-android.apk"
#>
param(
    [string]$Data = $(if (Test-Path "$env:USERPROFILE\DanyaVPN\android\libv2ray.aar") { "$env:USERPROFILE\DanyaVPN" } else { "$env:LOCALAPPDATA\DanyaVPN" }),
    [string]$Aar = "$Data\android\libv2ray.aar",
    # Распознавание QR (Apache 2.0): repo1.maven.org/maven2/com/google/zxing/core/3.5.3/core-3.5.3.jar
    [string]$Zxing = "$Data\android\zxing-core-3.5.3.jar",
    [ValidateSet('personal','public')][string]$Flavor = 'personal',
    [string]$GithubRepo = 'denbogos/danyavpn',
    [string]$Out = (Join-Path $PSScriptRoot 'build\DanyaVPN.apk'),
    [string]$Sdk = $(if (Test-Path "$Data\android\sdk\build-tools") { "$Data\android\sdk" } else { "$env:LOCALAPPDATA\Android\Sdk" })
)
$ErrorActionPreference = 'Stop'
if (-not $PSBoundParameters.ContainsKey('Out') -and $Flavor -eq 'public') {
    $Out = Join-Path $PSScriptRoot 'build\DanyaVPN-public.apk'
}
$bt = Join-Path $Sdk 'build-tools\35.0.0'
$androidJar = Join-Path $Sdk 'platforms\android-35\android.jar'
$b = Join-Path $PSScriptRoot 'build'
. "$PSScriptRoot/../../Geo-Assets.ps1"
$core = Get-DanyaGeoDir "$Data\core"
foreach ($f in $Aar, $Zxing, "$PSScriptRoot\fonts\Manrope.ttf", $androidJar, "$bt\aapt2.exe", "$core\geoip.dat", "$core\geosite.dat") { if (-not (Test-Path $f)) { throw "Нет файла: $f" } }

$profileDir = Join-Path $PSScriptRoot '..\..\generated'
$profileFiles = foreach ($mode in 'A-full', 'B-ai', 'C-noru') {
    $profile = Join-Path $profileDir "happ-mode-$mode.json"
    if (-not (Test-Path -LiteralPath $profile -PathType Leaf)) {
        throw "Нет профиля Android: $profile. Запустите Build-Routing.ps1 перед сборкой."
    }
    $profile
}

$overlayFile = Join-Path $PSScriptRoot '..\..\common\routing-overlay.json'
if (-not (Test-Path -LiteralPath $overlayFile -PathType Leaf)) {
    throw "Нет оверлея маршрутов: $overlayFile"
}

if (Test-Path -LiteralPath $b) {
    $resolvedBuildDir = (Resolve-Path -LiteralPath $b).Path
    if ($resolvedBuildDir -ne [IO.Path]::GetFullPath($b)) { throw "Неожиданный путь сборки: $resolvedBuildDir" }
    if ((Get-Item -LiteralPath $resolvedBuildDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Каталог сборки является ссылкой: $resolvedBuildDir" }
    Remove-Item -LiteralPath $resolvedBuildDir -Recurse -Force
}
New-Item -ItemType Directory -Force "$b\gen", "$b\classes", "$b\dex", "$b\assets","$b\aar" | Out-Null
if (-not (Test-Path "$PSScriptRoot\res\mipmap-xxxhdpi\ic_launcher.png")) { & pwsh -NoProfile -File "$PSScriptRoot\make-icons.ps1" }

Write-Host '1/6 движок и ресурсы'
Expand-Archive $Aar "$b\aar" -Force
Copy-Item -LiteralPath $profileFiles -Destination "$b\assets\"
Copy-Item -LiteralPath $overlayFile -Destination "$b\assets\routing-overlay.json"
Copy-Item "$core\geoip.dat", "$core\geosite.dat" "$b\assets\"
Copy-Item "$PSScriptRoot\fonts\Manrope.ttf" "$b\assets\manrope.ttf"   # шрифт (OFL, fonts\OFL.txt)

Write-Host '2/6 aapt2'
& "$bt\aapt2.exe" compile --dir "$PSScriptRoot\res" -o "$b\res.zip"; if ($LASTEXITCODE) { throw 'aapt2 compile' }
& "$bt\aapt2.exe" link -I $androidJar --manifest "$PSScriptRoot\AndroidManifest.xml" -o "$b\base.apk" `
    --java "$b\gen" -A "$b\assets" --min-sdk-version 26 --target-sdk-version 34 -0 dat "$b\res.zip"
if ($LASTEXITCODE) { throw 'aapt2 link' }

Write-Host "3/6 javac ($Flavor)"
& "$PSScriptRoot\..\..\Generate-BuildConfig.ps1" -Target java -Flavor $Flavor -GithubRepo $GithubRepo -OutFile "$b\gen\cc\danya\vpn\BuildConfig.java"
$src = @(Get-ChildItem "$PSScriptRoot\src", "$b\gen" -Recurse -Filter *.java | ForEach-Object FullName)
& javac -nowarn -encoding UTF-8 -source 8 -target 8 -bootclasspath $androidJar -classpath "$b\aar\classes.jar;$Zxing;$bt\core-lambda-stubs.jar" -d "$b\classes" @src 2>&1 |
    Where-Object { $_ -notmatch 'warning: \[options\]|^1 warning|^\d+ warnings' }
if ($LASTEXITCODE) { throw 'javac' }

Write-Host '4/6 d8'
$classJar = Join-Path $b 'app-classes.jar'
[IO.Compression.ZipFile]::CreateFromDirectory("$b\classes", $classJar)
& "$bt\d8.bat" --release --min-api 26 --lib $androidJar --output "$b\dex" $classJar "$b\aar\classes.jar" $Zxing
if ($LASTEXITCODE) { throw 'd8' }

Write-Host '5/6 сборка APK'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
Copy-Item "$b\base.apk" "$b\unsigned.apk"
$zip = [IO.Compression.ZipFile]::Open("$b\unsigned.apk", 'Update')
[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$b\dex\classes.dex", 'classes.dex')
[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$b\aar\jni\arm64-v8a\libgojni.so", 'lib/arm64-v8a/libgojni.so')
$zip.Dispose()
& "$bt\zipalign.exe" -p -f 4 "$b\unsigned.apk" "$b\aligned.apk"; if ($LASTEXITCODE) { throw 'zipalign' }

Write-Host "6/6 подпись ($Flavor)"
$sign = "$Data\android-signing"
if ($Flavor -eq 'public') {
    $ks = "$sign\danyavpn-public.jks"; $pass = "$sign\password-public.txt"
    $alias = 'danyavpn-public'; $dname = 'CN=DanyaVPN Public'
} else {
    $ks = "$sign\danyavpn.jks"; $pass = "$sign\password.txt"
    $alias = 'danyavpn'; $dname = 'CN=DanyaVPN'
}
if (-not (Test-Path $ks)) {
    New-Item -ItemType Directory -Force $sign | Out-Null
    $pw = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 24 | ForEach-Object { [char]$_ })
    Set-Content $pass $pw -NoNewline -Encoding ascii
    $keytool = (Get-Command keytool -ErrorAction SilentlyContinue).Source
    if (-not $keytool) { $keytool = Join-Path (Split-Path (Split-Path (Get-Command javac).Source)) 'bin\keytool.exe' }
    if (-not (Test-Path $keytool)) { $keytool = Get-ChildItem 'C:\Program Files\Java\*\bin\keytool.exe' | Select-Object -First 1 -ExpandProperty FullName }
    & $keytool -genkeypair -keystore $ks -storepass $pw -keypass $pw -alias $alias -keyalg RSA -keysize 3072 -validity 10000 `
        -dname $dname 2>&1 | Out-Null
    if ($LASTEXITCODE) { throw 'keytool' }
    Write-Host "Создан ключ подписи: $ks (не удалять!)" -ForegroundColor Yellow
}
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
& "$bt\apksigner.bat" sign --ks $ks --ks-pass "file:$pass" --out $Out "$b\aligned.apk"
if ($LASTEXITCODE) { throw 'apksigner' }
Remove-Item "$Out.idsig" -ErrorAction SilentlyContinue
Write-Host ("Готово [{0}]: {1} ({2:N1} МБ)" -f $Flavor, $Out, ((Get-Item $Out).Length / 1MB)) -ForegroundColor Green
