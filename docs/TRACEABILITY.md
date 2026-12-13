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
