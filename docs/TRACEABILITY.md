# Соответствие требованиям этапа 0

Пути к реализации отсчитываются от src/Z001Diag., имена тестов — от tests/Z001Diag.Tests. «Проверено» относится к автоматическим проверкам разработчика. Результаты внешней приёмки ведутся отдельно.

| Требование | Реализация | Проверка | Статус этапа |
|---|---|---|---|
| GEN-01 | Protocols/ReadOnlyGuard | GuardTests, IsolationTests | Проверено |
| GEN-02 | Protocols/Discovery, GuardedSocket | DiscoveryTests, IlSafetyTests, IsolationTests | Проверено на loopback |
| GEN-04 | Directory.Build.props, Z001Diag.Build | Е-01 | Кросс-публикация |
| GEN-05 | THIRD_PARTY.md, Z001Diag.Build | CheckLicenses | Проверено |
| GEN-06 | data/, Core/Catalog | CatalogTests, DataIntegrityTests | Проверено |
| SAFE-01 | Protocols/ReadOnlyGuard, DoipFrame | GuardTests | Проверено |
| SAFE-02 | Protocols/GuardedSocket | WireTests, IlSafetyTests, IsolationTests | Проверено |
| SAFE-03 | Protocols/ReadOnlyGuard | GuardTests | Сторож |
| SAFE-04 | Protocols/ReadOnlyGuard, Core/Catalog | GuardTests, IsolationTests | Проверено |
| SAFE-05 | Protocols/RequestLoad, RequestQueue, DiagnosticChannel | LoadTests, QueueTests, ExchangeTests | Ядро |
| SAFE-08 | Storage/Trace, Cli/Commands | TraceTests, аудит трасс в check | Проверено |
| SAFE-10 | Protocols/DoipFrame, ReadOnlyGuard | GuardTests, IlSafetyTests | Проверено |
| SAFE-11 | Protocols/ReadOnlyGuard | GuardTests.EveryDoipTypeHasAnExplicitDisposition | Проверено |
| ARCH-01 | Directory.Build.props, docs/DECISIONS.md | Сборки Debug и Release | Проверено |
| ARCH-02 | Z001Diag.slnx | ArchitectureTests | Проверено |
| ARCH-03 | Protocols/DiagnosticChannel, Storage/Trace, Simulator/Vehicle | ExchangeTests, TraceTests, SimulatorTests | Проверено |
| ARCH-04 | Storage/Trace, PcapExport | TraceTests, CliTests | Проверено |
| ARCH-05 | Protocols/RequestQueue, DiagnosticChannel | QueueTests, LoadTests | Проверено |
| ARCH-06 | Cli/Commands | CliTests, IsolationTests | Команды этапа 0 |
| ARCH-08 | Protocols/Discovery, сборка Linux | DiscoveryTests, Е-01 | Проверено |
| DATA-01 | data/, schema/, Core/Catalog | CatalogTests | Проверено |
| DATA-02 | data/signals, Core/Catalog | CatalogTests.EveryResearchExampleMatches | Проверено |
| DATA-03 | data/sources.yaml, data/LICENSES | CatalogTests, DataIntegrityTests | Проверено |
| DATA-04 | data/ | CatalogTests, DataIntegrityTests | Наполнение этапа 0 |
| DATA-05 | Core/Decoder | CatalogTests | Проверено |
| CONN-02 | Protocols/Discovery, Cli/Commands | DiscoveryTests, CliTests | Проверено |
| CONN-03 | Protocols/DiagnosticChannel | ExchangeTests, SimulatorTests | Проверено |
| ID-01 | Cli/Commands | CliTests, SimulatorTests | Функциональный и физический поиск |
| SIM-01 | Simulator/Server | ExchangeTests, SimulatorTests | Проверено |
| SIM-02 | data/models, Simulator/Vehicle | SimulatorTests, DataIntegrityTests | Модель 2024 |
| SIM-06 | Simulator/Program, Server | SimulatorTests, IsolationTests | Управление CLI |
| TEST-01 | tools/Z001Diag.Build | Cobertura с порогами | Проверено |
| TEST-02 | GuardTests, IlSafetyTests, IsolationTests | Е-02 | Проверено |
| TEST-05 | CatalogTests, DataIntegrityTests | Е-05 | Проверено |
| TEST-06 | build.sh, build.ps1, tools/Z001Diag.Build | Е-01, Е-04 | Общий исполнитель |
| DEP-01 | tools/Z001Diag.Build | Е-01, содержимое поставки | Три RID |
| DEP-03 | Directory.Build.props, CLI info, заголовок JSONL | CliTests, TraceTests | SemVer и RC |
| DOC-01 | README.md | Ревью и запуск примера | Заготовка RU/EN |
| DOC-03 | docs/DEVELOPMENT.md, docs/DECISIONS.md | Ревью | Заготовка |
| DOC-04 | SECURITY, DISCLAIMER, THIRD_PARTY, CHANGELOG, CONTRIBUTING, документы этапа | Ревью | Заготовки |

## Этап 1

Статусы отражают проверки на моделях. Для работы на автомобиле остаётся этап 7.

| Требование | Реализация | Проверка | Статус |
|---|---|---|---|
| GEN-03 | App/Strings, Shell | ResourceTests, WindowTests.E10 | RU и EN |
| GEN-08 | App/Shell, Workspace | WindowTests.E10 | Первый запуск |
| GEN-09 | App/Shell | Е-10, снимки | Собственное оформление |
| ARCH-07 | Storage/Locations в Library.cs | StorageTests | portable.flag и каталоги ОС |
| DATA-07 | Core/Catalog, Inspection, data/identity | CatalogTests, InspectionTests | Версия 1, общий SEA |
| CONN-01 | Core/Adapters, Protocols/Discovery | DiscoveryTests, ConnectionTests | Подмена карт, привязка |
| CONN-02 | Core/Connection, Protocols/Discovery | CliTests, WindowTests | UDP и TCP |
| CONN-03 | Protocols/DiagnosticChannel, data/nacks | ExchangeTests, SimulatorTests | Коды отказа, alive |
| CONN-04 | Core/Connection, Protocols/DiagnosticChannel | StageOneTests, ConnectionTests | З0-1, повторы без дублей |
| CONN-05 | Core/Connection.Refresh, App/Shell | WindowTests, ConnectionTests | P при наличии сигнала |
| CONN-06 | App/Workspace.History, Strings | WindowTests | Журнал шагов |
| CONN-07 | Core/Connection.DisposeAsync, Workspace | WindowTests, GuardTests | В этапе 1 только штатный сеанс |
| ID-01 | Core/Inspection, Cli/Commands | CliTests, InspectionTests | Функциональный и физический поиск |
| ID-02 | data/identity, Core/Inspection | StageOneTests, InspectionTests | 63 общих DID и поля шлюза |
| ID-03 | Core/Inspection.Predicted | InspectionTests | Профиль, причины, ручной выбор |
| ID-04 | Core/Passport, App/Views | InspectionTests, WindowTests | Паспорт |
| ID-05 | Core/Module, App/Views | InspectionTests | Чужой VIN, неизвестный, нет ответа |
| ID-06 | Core/Inspection.Compare | InspectionTests | Сравнение одного VIN |
| ID-07 | data/identity, Core/Inspection | InspectionTests | Экспериментальная конфигурация |
| SAFE-06 | Core/Safety, Connection, Workspace.Tick | ConnectionTests, WindowTests | Пороги и простой |
| SAFE-09 | Core/Connection, App/Workspace | ConnectionTests, SimulatorTests | Один тестер и задержки |
| UI-01 | App/Shell | WindowTests | 13 разделов |
| UI-03 | App/Shell, Desktop | Е-10 | Fluent, Inter, два размера |
| UI-04 | App/Views | Е-10, InspectionTests | Время, единицы, источник, байты |
| UI-05 | App/Workspace.ScanAsync | WindowTests | Прогресс и отмена |
| UI-06 | App/Shell.Failure, Storage/AppLog | StorageTests, CatalogTests | Журналы, изоляция ошибок |
| UI-07 | App/Workspace.ConnectAsync | WindowTests | Встроенный DoIP |
| UI-08 | App/Views.Frames | WindowTests, TraceTests | Поиск, фильтрация, экспорт |
| SIM-02 | Simulator/Vehicle, data/models | ModelTests, InspectionTests | Три модели |
| SIM-04 | Simulator/RecordedReplies | ModelTests | По адресу и байтам |
| TEST-03 | tests/Z001Diag.Tests | WindowTests, CliTests, StageOneTests | Headless, сокеты, снимки |
| TEST-04 | tests/traces | ModelTests.GoldenTraces | VIN и SOC |
| PERF-01 | Protocols/Discovery | CliTests | До 5 с с ожиданием UDP |
| REL-01 | Storage/Session | StorageTests, StageOneTests.CrashLeavesCommittedReadings | SQLite WAL, аварийное завершение |
| REL-02 | Storage/AppLog | StorageTests | Ротация и маска |
| REL-03 | Storage/Library, Core/Catalog | StorageTests, CatalogTests | Пропуск повреждений |
| REL-04 | Core/Connection, Workspace | StageOneTests, ConnectionTests | Частичный результат |
| RPT-02 | Storage/Library, App/Views | WindowTests, StorageTests | Список, открыть, удалить |

## Этап 2

| Требование | Реализация | Проверка | Статус |
|---|---|---|---|
| З1-1 | Protocols/DiagnosticChannel, TransportMessage | WindowTests, ExchangeTests | Проверено |
| З1-2…З1-6 | App/Shell, Views, Workspace | WindowTests, снимки | Проверено |
| З1-7 | Protocols/DiagnosticChannel, Core/Inspection | PeriodicTests, ExchangeTests, StageOneTests | Проверено |
| DTC-01 | Core/FaultReader, Cli/DtcCommand | StageTwoTests | Е-11 |
| DTC-02 | Core/DtcDecoder, App/FaultView | DtcTests, StageTwoWindow | Е-11 |
| DTC-03 | Core/FaultReader, DtcDecoder | DtcTests, StageTwoTests | Е-11 |
| DTC-04 | Core/DtcBook, data/dtc | BookTests, DictionaryTests | Е-11 |
| DTC-05 | Core/DtcBook, App/FaultView | BookTests, StageTwoWindow | Е-11 |
| DTC-06 | Storage/Checks, Core/Faults, CheckStorage | CheckTests, StageTwoTests, StageTwoWindow | Е-12 |
| DTC-07 | App/FaultView, Shell, Protocols/ReadOnlyGuard | GuardTests, StageTwoWindow | Е-11 |
| DTC-08 | Storage/DtcNotes | BookTests, StageTwoWindow | Е-12 |
| DATA-04 | tools/import-dtc.py, data/dtc | DictionaryTests | Выборка передана на проверку |
| UI-02 | App/Workspace, Views, FaultView | StageTwoWindow | Е-11, Е-12 |
| SIM-02 | Simulator/Vehicle, Server | ScenarioTests | Три модели |
| PERF-02 | Core/Inspection | StageTwoWindow с Z001_PERF | Предварительный замер, цель этапа 6 не достигнута |
