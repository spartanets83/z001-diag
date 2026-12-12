# Z001 Diag

## Русский

Z001 Diag — неофициальная программа диагностики Zeekr 001 по DoIP. Этап 0 поставляет CLI и отдельный симулятор для Windows 11. Для подключения по ENET предусмотрены проводная сетевая карта и пассивный кабель OBD-II → RJ45. Этот выпуск проверяется на локальной модели 2024 YOU. Чтение нагружает блоки. Гипотезы о батарее и адресах 2024 года имеют статус experimental.

Распакуйте ZIP своей архитектуры. В первом терминале запустите симулятор, во втором — диагностику. Команды PowerShell выполняются из каталога распакованного архива.

```powershell
.\Simulator\Z001Diag.Simulator.exe --ip 127.0.0.1 --groups 192
```

```powershell
.\Cli\Z001Diag.Cli.exe discover --ip 127.0.0.1
.\Cli\Z001Diag.Cli.exe identify --json
.\Cli\Z001Diag.Cli.exe dtc --ecu BECM
.\Cli\Z001Diag.Cli.exe read --ecu BECM --did 4801 --trace soc.jsonl
.\Cli\Z001Diag.Cli.exe audit --file soc.jsonl
.\Cli\Z001Diag.Cli.exe replay --file soc.jsonl
.\Cli\Z001Diag.Cli.exe export --file soc.jsonl --output soc.pcapng
```

Симулятор слушает UDP и TCP 13400. В базовом сценарии он пропускает запрос идентификации UDP, и через две секунды CLI переходит на TCP. Для чтения 4801 ожидайте 61,262 %. Имя файла для новой трассы должно быть свободно. По умолчанию CLI создаёт каталог сессии. Параметр `--data` задаёт папку YAML-дополнений. Команда `info` показывает версию и число расшифровок.

Сборка из корня репозитория требует .NET SDK по global.json. Запустите `./build.sh check` на Linux или `.\build.ps1 check` в PowerShell. Команда `./build.sh publish` создаёт самодостаточные каталоги трёх платформ и два ZIP в artifacts/stage-0. Исходники и данные имеют лицензию MIT и уведомления, указанные в THIRD_PARTY.md.

## English

Z001 Diag is an unofficial read-only DoIP diagnostic tool for Zeekr 001. Stage 0 ships a Windows 11 CLI and a standalone simulator. The intended hardware is a wired Ethernet adapter and a passive OBD-II to RJ45 ENET cable. The 2024 YOU profile is experimental. Reading an ECU places load on it. Stage 0 has been exercised against a local simulator.

Extract the ZIP for your Windows architecture and run the PowerShell commands above from its root in two terminals. The simulator defaults to a silent UDP gateway on loopback port 13400. Discovery switches to TCP after two seconds. The sample BECM read returns 61.262 %. Each diagnostic run writes a new trace. Use a fresh output filename for each run. Use `--json` for machine-readable output, `--data DIR` for local data overlays, and `info` for version information.

To build from source, install the .NET SDK specified in global.json and run `./build.sh check` or `.\build.ps1 check`. Use `./build.sh publish` for win-x64, win-arm64 and linux-x64. Build outputs live in artifacts/stage-0. The CLI and simulator work offline.

[Developer guide](docs/DEVELOPMENT.md) · [Safety](SECURITY.md) · [Release notes](RELEASE_NOTES.md) · [Third-party notices](THIRD_PARTY.md)
