<div align="center">

<img src="docs/assets/logo.png" alt="DanyaVPN" width="84" />

# DanyaVPN

**Нативный VPN-клиент для Windows и Android на базе Xray-core**

Без WebView2, рекламы и телеметрии · Единый интерфейс **Emerald Atlas**

[![Release](https://img.shields.io/github/v/release/denbogos/danyavpn?style=flat-square&color=10B981&label=Release)](https://github.com/denbogos/danyavpn/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-10%2F11_x64-0EA5E9?style=flat-square&logo=windows&logoColor=white)](https://github.com/denbogos/danyavpn/releases/latest)
[![Android](https://img.shields.io/badge/Android-8%2B_arm64-3DE4AF?style=flat-square&logo=android&logoColor=white)](https://github.com/denbogos/danyavpn/releases/latest)
[![Xray-core](https://img.shields.io/badge/Xray--core-26.12.22-6366F1?style=flat-square)](https://github.com/XTLS/Xray-core)
[![License](https://img.shields.io/badge/License-GPLv3-3B82F6?style=flat-square)](LICENSE)
[![Downloads](https://img.shields.io/github/downloads/denbogos/danyavpn/total?style=flat-square&color=10B981)](https://github.com/denbogos/danyavpn/releases)

**Windows 3.6.0 · Android 3.6.2**

**[⬇ Windows Setup (95,2 МБ)](https://github.com/denbogos/danyavpn/releases/download/v3.6.0/DanyaVPN-Setup-3.6.0-public.exe)** ·
**[Portable ZIP (95,1 МБ)](https://github.com/denbogos/danyavpn/releases/download/v3.6.0/DanyaVPN-Portable-3.6.0-public-win-x64.zip)** ·
**[Android APK (40,7 МБ)](https://github.com/denbogos/danyavpn/releases/download/v3.6.2-android/DanyaVPN-3.6.2-public.apk)** ·
**[SHA-256 Windows](https://github.com/denbogos/danyavpn/releases/download/v3.6.0/SHA256SUMS.txt)** · **[SHA-256 Android](https://github.com/denbogos/danyavpn/releases/download/v3.6.2-android/SHA256SUMS.txt)**

[Возможности](#возможности) · [Интерфейс](#интерфейс) · [Установка](#быстрый-старт) · [Защита](#защита-и-приватность) · [Сборка](#для-разработчиков)

<br/>

<picture>
  <source media="(prefers-color-scheme: light)" srcset="docs/assets/screen-light.png">
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screen-dark.png">
  <img src="docs/assets/screen-dark.png" alt="DanyaVPN для Windows — Emerald Atlas" width="100%">
</picture>

</div>

---

## Возможности

- **Универсальный транспорт** — `VLESS` (`Reality` / `Vision` / `XHTTP` / `TCP` / `WS` / `gRPC`), `VMess`, `Trojan`, `Shadowsocks`, `xrayjson`, подписки и **Clash / Mihomo YAML** (буфер обмена, файл, QR на Android).
- **3 режима маршрутизации** — **«Только ИИ»**, **«Кроме РФ»** (российские сайты, банки и LAN напрямую) и **«Всё»** + свой `routing-overlay.json` и автообновление RU-баз `runetfreedom`.
- **Защита от утечек** — системный `TUN`, **Split-DNS** (`Яндекс DoH` ↔ `1.1.1.1`), **Kill Switch**; на Windows — **WFP-фильтр DNS 53/853**, блокировка IPv6 и конфиг Xray через `stdin:`.
- **Нативный быстрый UI** — Windows на **Avalonia UI 11** (карта маршрута, графики, мини-панель, трей), Android на чистом SDK (плитка в шторке, история задержки, свайп подписок).
- **Темы** — Авто, Тёмная (Emerald), AMOLED и Светлая; свечение и анимации отключаются раздельно.
- **Проверяемые релизы** — обновления с GitHub Releases со сверкой `SHA256SUMS.txt`; публичная сборка без личных URL, ключей и телеметрии.

---

## Интерфейс

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/assets/android-ping.png" alt="DanyaVPN для Android" width="320" /><br/>
      <sub><b>Android</b> — главный экран, задержка и тест скорости</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/assets/android-history.png" alt="История задержки на Android" width="320" /><br/>
      <sub><b>Android</b> — история последних 24 замеров</sub>
    </td>
  </tr>
</table>

<details>
<summary><b>Другие темы и экраны (Светлая, AMOLED, настройки Windows и Android, трей)</b></summary>

<br/>

| Светлая тема (Windows) | AMOLED (Windows) |
| :---: | :---: |
| ![Светлая тема](docs/assets/screen-light.png) | ![AMOLED](docs/assets/screen-amoled.png) |

| Настройки Windows | Меню в системном трее |
| :---: | :---: |
| ![Настройки Windows](docs/assets/screen-settings.png) | ![Трей Windows](docs/assets/screen-tray.png) |

<p align="center">
  <img src="docs/assets/android-settings.png" alt="Настройки Android" width="320" />
</p>

</details>

---

## Быстрый старт

1. Скачайте дистрибутив из [Releases → Latest](https://github.com/denbogos/danyavpn/releases/latest) (суммы — в `SHA256SUMS.txt`).
2. Нажмите **«Добавить»** и вставьте ссылку/подписку (или импортируйте `YAML` / `JSON` / `TXT`, на Android — QR-код).
3. Выберите сервер, режим маршрутизации и включите VPN.

| Файл | Платформа | Размер | Назначение |
| :--- | :--- | :---: | :--- |
| [`DanyaVPN-Setup-3.6.0-public.exe`](https://github.com/denbogos/danyavpn/releases/download/v3.6.0/DanyaVPN-Setup-3.6.0-public.exe) | Windows 10/11 (x64) | 95,2 МБ | Установка с автозапуском без UAC |
| [`DanyaVPN-Portable-3.6.0-public-win-x64.zip`](https://github.com/denbogos/danyavpn/releases/download/v3.6.0/DanyaVPN-Portable-3.6.0-public-win-x64.zip) | Windows 10/11 (x64) | 95,1 МБ | Портативный запуск |
| [`DanyaVPN-3.6.2-public.apk`](https://github.com/denbogos/danyavpn/releases/download/v3.6.2-android/DanyaVPN-3.6.2-public.apk) | Android 8+ (`arm64-v8a`) | 40,7 МБ | Смартфоны и планшеты (`CN=DanyaVPN Public`) |

---

## Сравнение платформ

| Возможность | Windows | Android |
| :--- | :---: | :---: |
| VLESS (Reality / Vision / XHTTP), VMess, Trojan, Shadowsocks, Clash YAML | ✅ | ✅ |
| 3 режима маршрутизации + автообновление RU-баз | ✅ | ✅ |
| Split-DNS + Kill Switch | ✅ | ✅ |
| Темы: Авто / Тёмная / AMOLED / Светлая | ✅ | ✅ |
| Замер задержки группы и тест скорости | ✅ | ✅ |
| Обновления через GitHub Releases (SHA-256) | ✅ | ✅ |
| WFP-фильтр DNS 53/853, блокировка IPv6, конфиг через `stdin:` | ✅ | — |
| Карта маршрута, график за минуту, мини-панель, трей | ✅ | — |
| Исключения приложений (Split Tunneling) | — | ✅ |
| QR-сканер, плитка в шторке, история задержки, избранное | — | ✅ |
| Восстановление VPN после обновления | — | ✅ |

---

## Защита и приватность

- **Без ключей на диске (Windows):** конфиг Xray передаётся через `stdin:`, `config.json` не создаётся.
- **Изоляция ядра (Android):** Xray и замеры работают в отдельных процессах (`:core`, `:ping`).
- **Локальный SOCKS под паролем:** служебный порт защищён случайными учётными данными каждой сессии.
- **Чистый open-source профиль:** отсутствие секретов проверяется автоматически при сборке.

<details>
<summary><b>Схема маршрутизации и защиты трафика</b></summary>

```mermaid
flowchart LR
    Apps["Приложения"] --> TUN["TUN (Xray-core)"]
    TUN --> Guard["WFP 53/853 · IPv6 · Kill Switch"]
    Guard --> Rules["Split-DNS + режим маршрутизации"]
    Rules -->|"РФ / банки / LAN"| Direct["Напрямую"]
    Rules -->|"Остальное / ИИ"| Proxy["Выбранный VPN-узел"]
```

</details>

---

## Для разработчиков

<details>
<summary><b>Сборка из исходников и автотесты</b></summary>

**Требования**
- **Windows:** PowerShell 7 (`pwsh`), .NET 8 SDK, .NET Framework 4.8 (`csc.exe`), файлы ядра (`xray.exe`, `wintun.dll`, `geoip.dat`, `geosite.dat`, `xray.version`, `LICENSE`, `LICENSE-Wintun`).
- **Android:** PowerShell 7 (`pwsh`), JDK, Android SDK (`platforms;android-35`, `build-tools;35.0.0`), `libv2ray.aar`, `zxing-core-3.5.3.jar`, `geoip.dat`, `geosite.dat`.

```powershell
# Windows: Setup (.exe) + Portable (.zip)
pwsh -File clients\windows\Build-WindowsDist.ps1 -Flavor public -OutDir release-public

# Android: универсальный APK
pwsh -File clients\android\DanyaVPN\build.ps1 -Flavor public -Out release-public\DanyaVPN-3.6.2-public.apk

# Автотесты дистрибутива Windows (изолированно в %TEMP%)
pwsh -File clients\windows\tests\Test-WindowsSetup.ps1 -Flavor public -DistDir release-public
```

</details>

<details>
<summary><b>Структура репозитория</b></summary>

```text
danyavpn/
├── LICENSE                         # GNU General Public License v3.0
├── README.md
├── docs/assets/                    # Логотип и скриншоты интерфейса
└── clients/
    ├── common/                     # Общие списки доменов и routing-overlay.json
    ├── generated/                  # Профили маршрутизации (A-full, B-ai, C-noru)
    ├── Generate-BuildConfig.ps1    # Генератор BuildConfig (public / personal)
    ├── Build-Routing.ps1           # Сборка профилей маршрутизации
    ├── Geo-Assets.ps1              # Работа с базами geoip / geosite
    ├── personal.example.json       # Пустой шаблон для собственной сборки
    ├── windows/                    # DanyaVPN.App (Avalonia 11), Setup, tests
    └── android/DanyaVPN/           # Android-клиент (aapt2 → javac → d8 → apksigner)
```

</details>

---

## Известные ограничения и лицензия

- Нативное Android-приложение `mos.ru` проверяет наличие `tun0` на уровне ОС и не работает с включённым VPN; веб-версия `mos.ru` работает напрямую.
- Проект распространяется под лицензией **GNU GPLv3** ([`LICENSE`](LICENSE)). Сторонние компоненты: Xray-core (`MPL-2.0`), Wintun / Avalonia UI / SkiaSharp (`MIT`), шрифты Manrope / Inter (`OFL`), Twemoji Country Flags (`CC-BY 4.0`), ZXing (`Apache 2.0`).
