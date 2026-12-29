<div align="center">

<a href="#danyavpn"><img src="docs/assets/logo.png" alt="DanyaVPN" width="96" /></a>

# DanyaVPN

**DanyaVPN — нативный клиент для Windows и Android на базе Xray-core. Профили, подписки и раздельная маршрутизация.**

Без WebView2, рекламы и телеметрии.

[![Windows 2.5.2](https://img.shields.io/badge/Windows-2.5.2-3DE4AF?style=flat-square&logo=windows&logoColor=white)](https://github.com/denbogos/danyavpn/releases/latest)
[![Android 2.4.3](https://img.shields.io/badge/Android-2.4.3-3DE4AF?style=flat-square&logo=android&logoColor=white)](https://github.com/denbogos/danyavpn/releases/latest)
[![Xray-core 26.12.22](https://img.shields.io/badge/Xray--core-26.12.22-6366F1?style=flat-square)](https://github.com/XTLS/Xray-core)
[![License GPLv3](https://img.shields.io/badge/License-GPLv3-3B82F6?style=flat-square)](LICENSE)
[![Downloads](https://img.shields.io/github/downloads/denbogos/danyavpn/total?style=flat-square&color=10B981)](https://github.com/denbogos/danyavpn/releases)

Работает с любыми совместимыми серверами и подписками: `VLESS (Reality / Vision / XHTTP)`, `VMess`, `Trojan`, `Shadowsocks`, `xrayjson` и **Clash / Mihomo YAML**.

**[⬇ Windows Setup (94,6 МБ)](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Setup-2.5.2-public.exe)** · **[Portable ZIP (94,6 МБ)](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Portable-2.5.2-public-win-x64.zip)** · **[Android APK (arm64, 40,6 МБ)](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-2.4.3-public.apk)** · **[SHA-256](https://github.com/denbogos/danyavpn/releases/latest/download/SHA256SUMS.txt)**

[Интерфейс](#интерфейс) · [Почему DanyaVPN](#почему-danyavpn) · [Быстрый старт](#быстрый-старт-за-30-секунд) · [Защита](#безопасность-и-приватность) · [Сборка](#для-разработчиков)

</div>

---

## Интерфейс

<p align="center">
  <a href="https://raw.githubusercontent.com/denbogos/danyavpn/main/docs/assets/screen-dark.png">
    <picture>
      <source media="(prefers-color-scheme: light)" srcset="docs/assets/screen-light.png" />
      <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screen-dark.png" />
      <img src="docs/assets/screen-dark.png" alt="DanyaVPN 2.4.2 — главный экран (Windows, Avalonia UI 11)" width="900" />
    </picture>
  </a>
</p>

<details>
<summary><b>Светлая тема — главный экран Windows (Avalonia UI 11)</b></summary>
<p align="center">
  <a href="https://raw.githubusercontent.com/denbogos/danyavpn/main/docs/assets/screen-light.png">
    <img src="docs/assets/screen-light.png" alt="DanyaVPN 2.4.2 — светлая тема (главный экран Windows)" width="900" />
  </a>
</p>
</details>

<details>
<summary><b>Настройки — защита от утечек, обновления и базы маршрутизации</b></summary>
<p align="center">
  <a href="https://raw.githubusercontent.com/denbogos/danyavpn/main/docs/assets/screen-settings.png">
    <img src="docs/assets/screen-settings.png" alt="DanyaVPN 2.4.2 — настройки, защита и обновления" width="900" />
  </a>
</p>
</details>

<details>
<summary><b>Меню трея Windows — нативный DPI-рендерер (2.4.2)</b></summary>
<p align="center">
  <a href="https://raw.githubusercontent.com/denbogos/danyavpn/main/docs/assets/screen-tray.png">
    <img src="docs/assets/screen-tray.png" alt="DanyaVPN 2.4.2 — меню трея Windows и подменю маршрутов" width="760" />
  </a>
</p>
</details>

---

## Почему DanyaVPN

| Сильная сторона | Что это даёт |
| :--- | :--- |
| **Нативный UI без WebView2** | Windows-клиент работает на **Avalonia UI 11** со встроенным шрифтом Manrope, векторными флагами и единой карточкой телеметрии (Задержка / ↓ / ↑) — внешний WebView2 Runtime не нужен. |
| **Обход DPI (`VLESS + Reality`)** | Основной транспорт — `VLESS + Reality + xtls-rprx-vision` (TCP 443), плюс совместимость с `XHTTP`, `VMess`, `Trojan`, `Shadowsocks`, `xrayjson` и **Clash / Mihomo YAML**. |
| **3 чистых режима маршрутизации** | **«Только ИИ»**, **«Кроме РФ»** (российские сайты, банки и LAN напрямую) и **«Всё»** + собственный JSON-оверлей `routing-overlay.json`. |
| **Защита без утечек** | Системный TUN-адаптер (`Wintun`), WFP-фильтр портов `53 / 853`, блокировка глобального IPv6, **Split-DNS** и безразрывный **Kill Switch**. |
| **Проверяемость и автообновления** | Релизы с GitHub со сверкой `SHA256SUMS.txt` и тихое автообновление RU-баз `runetfreedom` с проверкой `.sha256sum` и `xray -test`. |

---

## Быстрый старт за 30 секунд

1. Скачайте нужный файл из [Releases → Latest](https://github.com/denbogos/danyavpn/releases/latest) или из таблицы ниже.
2. Нажмите **«Добавить»** и вставьте ссылку/подписку (или импортируйте файл YAML / JSON / TXT).
3. Выберите режим маршрутизации («Только ИИ», «Кроме РФ» или «Всё») и нажмите кнопку питания.

| Файл | Платформа | Размер | Когда выбрать |
| :--- | :--- | :---: | :--- |
| [`DanyaVPN-Setup-2.5.2-public.exe`](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Setup-2.5.2-public.exe) | Windows 10/11 (x64) | 94,6 МБ | Обычная установка с автозапуском без UAC |
| [`DanyaVPN-Portable-2.5.2-public-win-x64.zip`](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Portable-2.5.2-public-win-x64.zip) | Windows 10/11 (x64) | 94,6 МБ | Без установки: распаковать и запустить `DanyaVPN.exe` |
| [`DanyaVPN-2.4.3-public.apk`](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-2.4.3-public.apk) | Android 8+ (arm64-v8a) | 40,6 МБ | Смартфоны и планшеты (`CN=DanyaVPN Public`) |
| [`SHA256SUMS.txt`](https://github.com/denbogos/danyavpn/releases/latest/download/SHA256SUMS.txt) | Все | — | Контрольные суммы SHA-256 всех файлов релиза |

---

## Возможности по платформам

| Функция | Windows (`DanyaVPN.App`) | Android (`DanyaVPN`) |
| :--- | :---: | :---: |
| VLESS (Reality/XHTTP/TCP/WS/gRPC), VMess, Trojan, Shadowsocks | ✅ | ✅ |
| Подписки и парсер **Clash/Mihomo YAML** + импорт файла | ✅ | ✅ |
| 3 режима маршрутизации («Только ИИ», «Кроме РФ», «Всё») | ✅ | ✅ |
| RU-базы `runetfreedom` (автообновление + `SHA-256` + `xray -test`) | ✅ | ✅ |
| Split-DNS + блокировка утечек DNS (WFP 53 / 853) | ✅ | ✅ |
| Настраиваемый Kill Switch | ✅ | ✅ |
| Блокировка IPv6 (WFP + Xray) | ✅ | — |
| Конфиг Xray через `stdin:` (без записи ключей на диск) | ✅ | — |
| Обновления через GitHub Releases (`SHA256SUMS.txt`) | ✅ | ✅ |
| Интерфейс без WebView2 (Avalonia UI 11 + Manrope) | ✅ | — |
| Проверка задержки и скорости соединения | ✅ | ✅ |
| Тёмная / светлая / системная тема | ✅ | ✅ |

---

## Безопасность и приватность

- **Без ключей на диске (Windows):** конфигурация Xray передаётся через `stdin:` — файл `config.json` с ключами и UUID не сохраняется на диск.
- **Пароль на локальном прокси:** SOCKS-порт `10840` (`spd-in`) защищён случайными учётными данными каждой сессии (используется и при проверке обновлений).
- **Чистый публичный профиль:** в репозитории и `public`-сборках нет личных URL, ключей, IP-адресов и телеметрии — отсутствие секретов проверяется автотестами `9/9`.
- **Проверяемость сборок:** все артефакты сопровождаются `SHA256SUMS.txt`, APK подписан отдельным ключом `CN=DanyaVPN Public`.

<details>
<summary><b>Как устроена защита трафика (схема маршрутизации)</b></summary>

```mermaid
flowchart TD
    Apps["Приложения (браузеры, ИИ-клиенты, игры)"] --> TUN["TUN-адаптер DanyaVPN (Xray-core + Wintun)"]
    TUN --> WFP["WFP-фильтр портов 53 / 853 (без утечки DNS)"]
    WFP --> IPv6["Блокировка глобального IPv6 (WFP + Xray)"]
    IPv6 --> KS["Kill Switch (блокировка вне VPN / LAN при обрыве)"]
    KS --> SDNS["Split-DNS + 3 режима маршрутизации + routing-overlay.json"]
    SDNS -->|"РФ / банки / локальная сеть"| Direct["Напрямую"]
    SDNS -->|"Остальное / ИИ-сервисы"| Proxy["Выбранный VPN-узел (VLESS / Reality)"]
```

</details>

---

## Для разработчиков

<details>
<summary><b>Сборка из исходников и автотесты</b></summary>

### Требования
- **Windows:** PowerShell 7 (`pwsh`), .NET 8 SDK, встроенный .NET Framework 4.8 (`csc.exe`), файлы ядра (`xray.exe`, `wintun.dll`, `geoip.dat`, `geosite.dat`, `xray.version`, `LICENSE`, `LICENSE-Wintun`).
- **Android:** PowerShell 7 (`pwsh`), JDK, Android SDK (`platforms;android-35`, `build-tools;35.0.0`), `libv2ray.aar`, `zxing-core-3.5.3.jar`, `geoip.dat`, `geosite.dat`.

```powershell
# Windows: автономный Setup (Avalonia UI 11, без WebView2) + Portable ZIP
pwsh -File clients\windows\Build-WindowsDist.ps1 -Flavor public -OutDir release-public

# Android: универсальный APK (подпись отдельным ключом danyavpn-public.jks)
pwsh -File clients\android\DanyaVPN\build.ps1 -Flavor public -Out release-public\DanyaVPN-2.4.3-public.apk

# Автотесты дистрибутивов Windows (изолированно в %TEMP%)
pwsh -File clients\windows\tests\Test-WindowsSetup.ps1 -Flavor public -DistDir release-public
```

</details>

<details>
<summary><b>Структура проекта</b></summary>

```text
danyavpn/
├── LICENSE                         # GNU General Public License v3.0
├── README.md
├── docs/
│   └── assets/                     # Логотип и скриншоты интерфейса
└── clients/
    ├── common/                     # Общие списки доменов и routing-overlay.json
    ├── generated/                  # Предсобранные профили маршрутизации (A-full, B-ai, C-noru)
    ├── Generate-BuildConfig.ps1    # Генератор BuildConfig (C# / Java) для public / personal
    ├── Build-Routing.ps1           # Генерация профилей маршрутизации
    ├── Geo-Assets.ps1              # Работа с базами geoip / geosite
    ├── personal.example.json       # Пустой шаблон для собственной сборки
    ├── windows/
    │   ├── DanyaVPN.App/           # Клиент Windows (.NET 8 + Avalonia UI 11, без WebView2)
    │   ├── DanyaVPN.Setup/         # Лёгкий установщик (.NET Framework 4.8 + PE-overlay)
    │   ├── tests/                  # Изолированные автотесты установщика и дистрибутива
    │   └── Build-WindowsDist.ps1   # Сборка Setup (.exe) и Portable (.zip)
    └── android/
        └── DanyaVPN/               # Android-клиент (без Gradle: aapt2 → javac → d8 → apksigner)
```

</details>

---

## Известные ограничения

- Нативное Android-приложение `mos.ru` проверяет наличие `tun0` на уровне ОС и не работает с включённым VPN; веб-версия `mos.ru` работает напрямую.

---

## Лицензия

Проект распространяется под лицензией **GNU General Public License v3.0** — см. [`LICENSE`](LICENSE).
В состав пакетов входят компоненты сторонних проектов под их собственными лицензиями (Xray-core — MPL-2.0, Wintun, Avalonia UI / SkiaSharp — MIT, шрифты Manrope / Inter — OFL, Twemoji Country Flags — CC-BY 4.0, ZXing — Apache 2.0).
