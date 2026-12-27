# DanyaVPN для Android

Своё приложение вместо Happ/INCY: большая кнопка ВКЛ/ВЫКЛ, три маршрута («Только ИИ», «Всё кроме РФ»,
«Всё через VPN»), «Блокировать рекламу», трафик за месяц, плитка в шторке, светлая/тёмная тема по системе.

## Как устроено
- Ядро — libv2ray.aar (github.com/2dust/AndroidLibXrayLite, Xray-core 26.10.31), TUN передаётся в Xray
  через `startLoop(config, tunFd)`. Само приложение исключено из VPN (`addDisallowedApplication`) — без петли.
- Порядок правил как на ПК: сервер и локалка напрямую → IPv6 в блок (приложения переходят на IPv4, а не идут
  мимо VPN) → реклама → «через VPN» → «напрямую» → остальное. «Прокси по приложениям» нет — всё через туннель.
- Ссылка сервера хранится только в памяти приложения. Импорт: ⚙ → «Ссылка сервера из буфера» или с ПК:
  `adb shell am start -n cc.danya.vpn/.MainActivity --es link "vless://…"`.
- Пинг до сервера — один раз при подключении (без «шторма» новых соединений).

## Сборка (без Gradle)
```
pwsh -File build.ps1 -Out "$env:USERPROFILE\Desktop\Claude\DanyaVPN\Приложения\DanyaVPN-android.apk"
```
Нужно: Android SDK (platforms;android-35, build-tools;35.0.0), JDK, `%LOCALAPPDATA%\DanyaVPN\android\libv2ray.aar`,
базы в `%LOCALAPPDATA%\DanyaVPN\core`. Ключ подписи — `%LOCALAPPDATA%\DanyaVPN\android-signing`
(не терять: без него обновление поверх не встанет, придётся удалять приложение).
Для обновления увеличьте `versionCode` в AndroidManifest.xml.

## Обновления (через наш сервер)
1. Увеличить `versionCode`/`versionName` в AndroidManifest.xml, собрать `build.ps1`.
2. `pwsh -File Publish-Update.ps1 -Notes "что нового"` — кладёт APK и базы сайтов на сервер.
3. Телефоны проверяют раз в сутки (или ⚙ → «Проверить обновления»), показывают плашку
   «Есть обновление → установить»; после установки VPN включается сам, если был включён.
Сервер раздаёт файлы только на 127.0.0.1:8088 (служба `pvpn-updates`), снаружи их не видно;
настройка — `server/setup-updates.sh`. Только базы: `Publish-Update.ps1 -GeoOnly`.

## Откат
Удалить приложение DanyaVPN на телефоне и включить INCY/Happ как раньше — они не затрагиваются.
