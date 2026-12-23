# Z001 Diag

## Русский

**[Подробная инструкция: программа и проверка автомобиля](ИНСТРУКЦИЯ.md)** · [Руководство и чек-лист Е.2](docs/GUIDE.ru.md) · [English guide](docs/GUIDE.en.md)

Для проверки на машине используйте переносной ZIP. Сверьте SHA-256 по SHA256SUMS. В архиве руководство лежит в docs, в окне — «Справка и версия». В «Сессиях и отчётах» доступны сравнение, графики, HTML, PDF и экспорт ZIP. Перед передачей выберите уровень приватности и проверьте содержимое.

Z001 Diag — неофициальная программа диагностики Zeekr 001 по DoIP. В архив входят окно, CLI и отдельный симулятор для Windows 11. Для подключения по ENET предусмотрены проводная сетевая карта и пассивный кабель OBD-II → RJ45. Этот выпуск проверяется на локальной модели 2024 YOU. Чтение нагружает блоки. Гипотезы о батарее и адресах 2024 года имеют статус experimental.

Распакуйте ZIP своей архитектуры. Запустите `App/Z001Diag.App.exe`, подтвердите предупреждение, подключите ENET-кабель и нажмите «Найти автомобиль». Выберите «Поиск блоков» для краткой проверки или «Полная проверка» для полного опроса. Для автономного просмотра откройте «Сессии и отчёты». Трассы и базы содержат полные идентификаторы. Демо-режима в программе нет. Для разработки встроенный симулятор включается переменной окружения `Z001_DEMO=1`.

В разделе «Ошибки» выберите код и нажмите «Считать подробности». Снимки и расширенные данные читаются по запросу. Сравнение доступно для проверок одного VIN. Кнопка «Стереть ошибки…» стирает коды в выбранных блоках после полной проверки, на стоянке; снимки остаются в сессии.

Для CLI используйте два терминала. В первом терминале запустите симулятор, во втором — диагностику. Команды PowerShell выполняются из каталога распакованного архива.

```powershell
.\Simulator\Z001Diag.Simulator.exe --ip 127.0.0.1 --groups 192
```

```powershell
.\Cli\Z001Diag.Cli.exe discover --ip 127.0.0.1
.\Cli\Z001Diag.Cli.exe identify --json
.\Cli\Z001Diag.Cli.exe dtc --all --json
.\Cli\Z001Diag.Cli.exe dtc --ecu BECM --details P0AA6-1C --json
.\Cli\Z001Diag.Cli.exe dtc --compare $sessionA $sessionB --json
.\Cli\Z001Diag.Cli.exe read --ecu BECM --did 4801 --trace soc.jsonl
.\Cli\Z001Diag.Cli.exe audit --file soc.jsonl
.\Cli\Z001Diag.Cli.exe replay --file soc.jsonl
.\Cli\Z001Diag.Cli.exe export --file soc.jsonl --output soc.pcapng
```

Для сравнения задайте $sessionA и $sessionB по полям session двух запусков dtc --all. Симулятор слушает UDP и TCP 13400. В базовом сценарии он пропускает запрос идентификации UDP, и через две секунды CLI переходит на TCP. Для чтения 4801 ожидайте 61,262 %. Имя файла для новой трассы должно быть свободно. По умолчанию CLI создаёт каталог сессии. Параметр `--data` задаёт папку YAML-дополнений. Команда `info` показывает версию и число расшифровок.

Откройте «Параметры», выберите набор и запустите наблюдение. Для экспорта CSV остановите запись. Исследование требует подтверждения стоянки. В движении доступны скорость и разрешённые параметры, прочитанные на стоянке в этом подключении. Для десятиминутного теста выполните `./build.sh e13`.

Откройте «Батарея» и запросите снимок. В «Зарядка и 12 В» начните запись и остановите её после роста SOC BMS минимум на 30 п. п. Сохраняйте измерения только при безопасном питании. Отдельный тест DC занимает около 11 минут и запускается командой `./build.sh e18`.

Сборка из корня репозитория требует .NET SDK по global.json. Запустите `./build.sh check` на Linux или `.\build.ps1 check` в PowerShell. Команда `./build.sh publish` создаёт самодостаточные каталоги трёх платформ и три ZIP в artifacts/stage-7-rc10. Исходники и данные имеют лицензию MIT и уведомления, указанные в THIRD_PARTY.md.

## English

[User guide and E.2 checklist](docs/GUIDE.en.md)

Use the portable ZIP for field tests. Verify SHA-256 against SHA256SUMS. Read the guide in docs or Help & about. Sessions & reports offers comparison, charts, HTML, PDF and ZIP export. Choose a privacy level and inspect the output before sharing.

Z001 Diag is an unofficial DoIP diagnostic tool for Zeekr 001. It reads data; the only change it can make in the car is clearing fault codes on your command. The archive includes a Windows 11 desktop application, CLI and a standalone simulator. The intended hardware is a wired Ethernet adapter and a passive OBD-II to RJ45 ENET cable. The 2024 YOU profile is experimental. Reading an ECU places load on it. Testing so far uses a local simulator.

Extract the ZIP for your Windows architecture. Open `App/Z001Diag.App.exe`, accept the first-run warning, plug in the ENET cable and choose **Connect**. Use **Find modules** or **Full check**. Open saved sessions offline from **Sessions & reports**. Traces and databases retain full identifiers. There is no demo mode; for development the built-in simulator is enabled with `Z001_DEMO=1`.

In the faults view, select a code and choose **Read details** for snapshots and extended records. Compare checks for the same VIN offline. “Clear faults…” clears the codes of the chosen modules after a full check while parked; their snapshots stay in the session.

For the CLI, run the PowerShell commands above from its root in two terminals. The simulator defaults to a silent UDP gateway on loopback port 13400. Discovery switches to TCP after two seconds. The sample BECM read returns 61.262 %. Each diagnostic run writes a new trace. Use a fresh output filename for each run. Use `--json` for machine-readable output, `--data DIR` for local data overlays, and `info` for version information.

Select a live preset and stop recording before exporting CSV. Research requires confirmation while parked. Driving permits speed and eligible signals already read while parked on this connection. Run `./build.sh e13` for the ten-minute recording test.

Read the battery snapshot or record charging until BMS SOC increases by at least 30 percentage points. Run `./build.sh e18` for the separate 11-minute DC test.

To build from source, install the .NET SDK specified in global.json and run `./build.sh check` or `.\build.ps1 check`. Use `./build.sh publish` for win-x64, win-arm64 and linux-x64. Build outputs live in artifacts/stage-7-rc10. The CLI and simulator work offline.

[Developer guide](docs/DEVELOPMENT.md) · [Safety](SECURITY.md) · [Release notes](RELEASE_NOTES.md) · [Third-party notices](THIRD_PARTY.md)

### Подключение мультимедиа

Скачайте [Android SDK Platform-Tools](https://developer.android.com/tools/releases/platform-tools). В архиве программы adb нет. На странице «Мультимедиа» включите ADB и сохраните полный путь к доверенному adb.exe либо оставьте поле пустым для поиска в PATH. Указанный исполняемый файл запускается с правами пользователя. Подключите DHU кабелем USB для передачи данных. В инженерном меню выберите ADB → Peripheral, подтвердите отладку на DHU, нажмите «Найти устройства» и выберите DHU. При пустом списке проверьте кабель, режим USB и драйвер. При unauthorized разрешите отладку и повторите поиск, при offline переподключите кабель. После диагностики отключите отладку на DHU. Подключение DoIP работает самостоятельно.
