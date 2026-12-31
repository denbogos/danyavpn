<div align="center">

<a href="#интерфейс"><img src="docs/assets/logo.png" alt="DanyaVPN" width="96" /></a>

# DanyaVPN · Emerald Atlas 3.1

**DanyaVPN — нативный клиент для Windows и Android на базе Xray-core. Профили, подписки и раздельная маршрутизация.**

Без WebView2, рекламы и телеметрии.

[![Windows 3.5.2](https://img.shields.io/badge/Windows-3.5.2-3DE4AF?style=flat-square&logo=windows&logoColor=white)](https://github.com/denbogos/danyavpn/releases/latest)
[![Android 3.5.2](https://img.shields.io/badge/Android-3.5.2-3DE4AF?style=flat-square&logo=android&logoColor=white)](https://github.com/denbogos/danyavpn/releases/tag/v3.5.2)
[![Xray-core 26.12.22](https://img.shields.io/badge/Xray--core-26.12.22-6366F1?style=flat-square)](https://github.com/XTLS/Xray-core)
[![License GPLv3](https://img.shields.io/badge/License-GPLv3-3B82F6?style=flat-square)](LICENSE)
[![Downloads](https://img.shields.io/github/downloads/denbogos/danyavpn/total?style=flat-square&color=10B981)](https://github.com/denbogos/danyavpn/releases)

Работает с любыми совместимыми серверами и подписками: `VLESS (Reality / Vision / XHTTP)`, `VMess`, `Trojan`, `Shadowsocks`, `xrayjson` и **Clash / Mihomo YAML**.

**[⬇ Windows Setup (95,1 МБ)](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Setup-3.5.2-public.exe)** · **[Portable ZIP (95,1 МБ)](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Portable-3.5.2-public-win-x64.zip)** · **[Android APK (arm64, 40,6 МБ)](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-3.5.2-public.apk)** · **[SHA-256](https://github.com/denbogos/danyavpn/releases/latest/download/SHA256SUMS.txt)**

[Интерфейс](#интерфейс) · [Почему DanyaVPN](#почему-danyavpn) · [Быстрый старт](#быстрый-старт-за-30-секунд) · [Защита](#безопасность-и-приватность) · [Сборка](#для-разработчиков)

</div>

---

## Восстановление соединения

**Windows и Android.** При проверке скорости цифры остаются на месте. Тонкая линия показывает, что измеряется сейчас — приём или отдача. Результат появляется сразу по завершении замера.

**Android.** Во время замера над активным показателем появляется «Стоп». Нажмите на блок скорости, чтобы прервать проверку. В режиме энергосбережения индикатор меняет положение без анимации.

После двух неудачных проверок клиент повторяет подключение к выбранному серверу. Автоматический выбор сервера и режим «Топ-3» удалены из всех сборок. Если раньше был выбран «Авто», выберите профиль вручную.

**Android.** При обновлении приложение восстанавливает ранее включённый VPN. Если система блокирует фоновый запуск, откройте приложение в течение суток после обновления. На vivo для запуска без открытия приложения разрешите автозапуск DanyaVPN. После ручного отключения VPN не включится сам. Заголовок настроек закреплён. Прокручивайте список, а для закрытия тяните за шапку.

**Windows.** Дата рядом с RU-базой показывает, когда файлы активного комплекта были записаны на ПК.

В Windows выбор темы сразу меняет оформление окна. Убрана лишняя полоска предпросмотра, исправлены цвета меню при смене темы.

## Связь и оформление

Откройте сведения о подключении, чтобы увидеть выбранный профиль и время последней успешной проверки. Клиент различает отсутствие сети и отсутствие ответа через VPN. При ошибке нажмите «Повторить». Новых фоновых замеров на Android нет.

В Windows откройте «Настройки → Внешний вид». Пункт «Подсветка под курсором» управляет бликом на кнопке и карточках. Он включён по умолчанию. Свечение кнопки и линии на карте, а также движение орбит регулируются отдельно. Для перехода между разделами настроек используйте Ctrl+Tab и Ctrl+Shift+Tab.

## Интерфейс

### Emerald Atlas 3.5.2 для Windows

В разделе «Внешний вид» выберите системную, тёмную, светлую тему или AMOLED. Щелчок по задержке запускает замер и открывает график за минуту. В мини-панели статистику можно свернуть и раскрыть. В разделе «Внешний вид» свечение кнопки и маршрута можно отключить отдельно от движения орбит. Если подключение не удалось, нажмите на строку под статусом, чтобы посмотреть подробности и повторить попытку.

Нажмите на блок скорости, чтобы начать замер. Подсветка переходит от приёма к отдаче, а цифры обновляются по мере передачи данных. Повторный клик останавливает тест. Кнопка «Измерить задержку» проверяет выбранную группу и показывает, сколько серверов уже ответили или завершили проверку с ошибкой.

Нажмите на глобус, чтобы открыть график трафика. В развёрнутой мини-панели можно сменить сервер и посмотреть график приёма и отдачи за последние 30 секунд.

![Главное окно Windows с демонстрационными профилями](docs/assets/screen-dark.png)

<details>
<summary>AMOLED, светлая тема и настройки Windows</summary>

![AMOLED](docs/assets/screen-amoled.png)

![Светлая тема](docs/assets/screen-light.png)

![Настройки Windows](docs/assets/screen-settings.png)

![Подсветка под курсором в светлой теме](docs/assets/appearance-light.png)

</details>

### Android

В Android 3.5.2 нажмите на задержку для просмотра последних 24 успешных замеров текущего сеанса. Для быстрой проверки удерживайте число в мс. Переключайте подписки свайпом по списку серверов. Потяните панель вниз за заголовок, чтобы закрыть её. Для проверки серверов группы нажмите «Обновить задержку». Во время замера скорости видны приём и отдача. Нажмите на скорость ещё раз, чтобы остановить тест.

После проверки одного сервера его задержка ненадолго подсвечивается прямо в строке. Статистика трафика остаётся видимой.

При смене вкладки строки серверов появляются плавно. Пять сегментов показывают задержку до сервера. В настройках можно отключить движение орбит и тактильный отклик. В разделе «Интерфейс» свечение включается отдельно. При энергосбережении и в фоне свечение и движение орбит отключаются автоматически. Подробности ошибки подключения открываются по нажатию на статус.

<p>
<img src="docs/assets/android-ping.png" width="46%" alt="Подключение на Android" />
<img src="docs/assets/android-history.png" width="46%" align="top" alt="История задержки за сеанс на Android" />
</p>

<details>
<summary>Настройки Android</summary>
<p>
<img src="docs/assets/android-settings.png" width="46%" align="top" alt="Настройки интерфейса Android" />
</p>
</details>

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
| [`DanyaVPN-Setup-3.5.2-public.exe`](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Setup-3.5.2-public.exe) | Windows 10/11 (x64) | 95,1 МБ | Обычная установка с автозапуском без UAC |
| [`DanyaVPN-Portable-3.5.2-public-win-x64.zip`](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-Portable-3.5.2-public-win-x64.zip) | Windows 10/11 (x64) | 95,1 МБ | Без установки: распаковать и запустить `DanyaVPN.exe` |
| [`DanyaVPN-3.5.2-public.apk`](https://github.com/denbogos/danyavpn/releases/latest/download/DanyaVPN-3.5.2-public.apk) | Android 8+ (arm64-v8a) | 40,6 МБ | Смартфоны и планшеты (`CN=DanyaVPN Public`) |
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
pwsh -File clients\android\DanyaVPN\build.ps1 -Flavor public -Out release-public\DanyaVPN-3.5.2-public.apk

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
