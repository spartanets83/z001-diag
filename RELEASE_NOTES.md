# Z001 Diag 0.2.0-rc.1 · stage-1-rc1

## Подключение и паспорт

| Требования | Возможности |
|---|---|
| GEN-03, GEN-08, GEN-09, UI-01, UI-03…08 | Окно Avalonia 12, русский и английский, темы Fluent, предупреждение, встроенный симулятор, просмотр обмена и экспорт |
| CONN-01…07, PERF-01, SAFE-06, SAFE-09 | Карта, UDP и прямой TCP, активация и alive check, контроль 12 В и простоя, журнал, восстановление с проверкой VIN |
| DATA-07, ID-01…07 | Функциональный и физический поиск, профили, паспорт, предупреждения целостности, конфигурация и сравнение |
| ARCH-07, REL-01…04, RPT-02 | Переносной режим, сессии SQLite WAL, библиотека, ротация журналов с масками |
| SIM-02, SIM-04, TEST-03, TEST-04 | Три синтетические модели, трассы, задержки и обрывы, Headless и сквозные тесты CLI |

Исправлены З0-1…З0-6 из [протокола](docs/acceptance/stage-0.md). Тишина не вызывает повторную активацию. Для позднего ответа действует окно 5 с. IL-проверка запрещает сетевые обёртки, включая NetworkStream. Каталог поставляется в блочном YAML. Логические адреса в выводе CLI и JSON теперь строки вида `0x1001`. Коды NACK 02…08 имеют пояснения.

## Как проверить

1. Распакуйте ZIP для Windows 11 и запустите `App/Z001Diag.App.exe`. После предупреждения выберите демо 2024. Нажмите «Поиск блоков», затем «Прочитать паспорт». На модели отвечают 56 блоков. HUD отвечает только физически, WAM спит, у CEM другой VIN. В «Обзоре» указаны 192 группы, выпуск 2024.02 и пробег 16 980 км. После отключения откройте осмотр из библиотеки.
2. Для CLI закройте демо, запустите `Simulator/Z001Diag.Simulator.exe`. В другом терминале выполните `Cli/Z001Diag.Cli.exe identify --json --trace inspection.jsonl`, затем `Cli/Z001Diag.Cli.exe audit --file inspection.jsonl`. Для короткого поиска добавьте `--scope search`.
3. В исходниках выполните `./build.sh check` или `./build.ps1 check` в PowerShell. Команда `./build.sh publish` создаёт поставки win-x64, win-arm64 и linux-x64. В artifacts/stage-1/latest-check.txt указан каталог с TRX, покрытием и аудитом. Снимки — в screenshots. Подробности по кодам в [TRACEABILITY](docs/TRACEABILITY.md).

## Границы проверки

Проверено на loopback и в Avalonia.Headless под Linux. Заголовки PE проверяются отдельно от запуска под Windows. Подключений к автомобилям не было. Адреса и идентификация 2024 года экспериментальные. Синтетические префиксы VIN служат для демо. Для неизвестной машины выбирается SEA, профиль можно указать вручную. Режим P показывается только при наличии соответствующего сигнала. Значение DD0A само по себе положения селектора не подтверждает. Сессии и экспортированные трассы содержат полные идентификаторы.

Полная работа с DTC, параметры и исследование, батарея, ADB, отчёты и проверка на реальной машине остаются для этапов 2–7.

## Нативные компоненты ZIP win-arm64

Поле Machine из заголовка PE. Одинаковые имена из нескольких каталогов объединены.

| PE | Machine | Каталоги |
|---|---|---|
| Microsoft.DiaSymReader.Native.arm64.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| System.IO.Compression.Native.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| Z001Diag.App.exe | 0xAA64 ARM64 | App |
| Z001Diag.Cli.exe | 0xAA64 ARM64 | Cli |
| Z001Diag.Simulator.exe | 0xAA64 ARM64 | App, Simulator |
| av_libglesv2.dll | 0xAA64 ARM64 | App |
| clretwrc.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| clrgc.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| clrgcexp.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| clrjit.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| coreclr.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| createdump.exe | 0xAA64 ARM64 | App, Cli, Simulator |
| e_sqlite3.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| hostfxr.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| hostpolicy.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| libHarfBuzzSharp.dll | 0xAA64 ARM64 | App |
| libSkiaSharp.dll | 0xAA64 ARM64 | App |
| mscordaccore.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| mscordaccore_arm64_arm64_10.0.1626.57010.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| mscordbi.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| mscorrc.dll | 0xAA64 ARM64 | App, Cli, Simulator |
| msquic.dll | 0xAA64 ARM64 | App, Cli, Simulator |
