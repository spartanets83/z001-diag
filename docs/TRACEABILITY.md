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
| SAFE-12 | Protocols/ReadOnlyGuard, DiagnosticChannel, Core/Clearing | ClearingTests, GuardTests | Решение 23.12.2026 |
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
| DTC-07 | App/ClearView, Core/Clearing, Reports/Report | ClearingTests, StageTwoWindow | Решение 23.12.2026 |
| DTC-08 | Storage/DtcNotes | BookTests, StageTwoWindow | Е-12 |
| DATA-04 | tools/import-dtc.py, data/dtc | DictionaryTests | Выборка передана на проверку |
| UI-02 | App/Workspace, Views, FaultView | StageTwoWindow | Е-11, Е-12 |
| SIM-02 | Simulator/Vehicle, Server | ScenarioTests | Три модели |
| PERF-02 | Core/Inspection | StageTwoWindow с Z001_PERF | Предварительный замер, цель этапа 6 не достигнута |

## Этап 3 · проверка на локальных моделях

| Требование | Реализация | Проверка | Статус этапа |
|---|---|---|---|
| REL-01 · З2-1 | Storage, upsert readings | StageOneTests | Сохранение порядка |
| DATA-04 · З2-2, З3-3 | data/dtc, App/FaultView, Cli | DictionaryTests | Оригинал для непроверенных строк. Доля смысловых ошибок требует выборочной приёмки |
| CONN-04 · З2-3 | Protocols/DiagnosticChannel | PeriodicTests, StageOneTests | Замер в RELEASE_NOTES |
| DTC-01 · З2-4 | Core, опрос 19 | DtcTests | 31 для необязательных списков |
| DTC-06 · З2-4 | Core/Faults | CheckTests | Полнота по блокам |
| UI-02 · З2-5 | App/FaultView | StageTwoWindow | Снимки |
| DTC-08 · З2-6 | Storage/DtcNotes | BookTests | Блок и код |
| LIVE-01 | Core/Parameter, App/LiveView | LiveTests | Каталог |
| LIVE-02 · З3-5 | Core/Live, App/Monitor | LiveTests | Е-13 |
| LIVE-03 | App/LiveView, Storage/Recording | LiveTests | Е-13 |
| LIVE-04 | data/live.yaml, App/Monitor | LiveTests | Наборы |
| LIVE-05 · З3-1 | Core/Connection, App/LiveView, Protocols/ReadOnlyGuard | StageThreeTests, StageFourTests.E14PhysicalPolicy, IlSafetyTests | Е-14, одинаковые правила на всех картах |
| LIVE-06 | Core/Live, App/LiveView | LiveTests | Е-13 |
| LIVE-07 | data/live.yaml (accel), Core/Catalog, App/Monitor, App/LiveView | AccelerationTests.AlternateModuleIsDriveSafeForTheSameSignalsOnly, CurrentAndVoltageTogetherWhileDriving | Запасной блок 0x1695 в движении, на машине не проверено |
| LIVE-08 | Core/Live (Together, Combined) | AccelerationTests.CurrentAndVoltageTogetherWhileDriving | Один запрос на два DID, возврат к одиночным |
| SAFE-03 | Core/Extended, Protocols | StageThreeTests, GuardTests | Е-16 |
| SAFE-05 | Protocols, Core/Connection | LiveTests, StageThreeTests | Е-13, Е-14 |
| RES-01 | Core/Research, App/ResearchView | ResearchTests, StageFourTests | Е-15 |
| RES-02 | Core/Research | ResearchTests | Е-15 |
| RES-03 | Core/Research, App/ResearchView | ResearchTests, StageFourTests | Список и возобновление |
| RES-04 | Core/Findings, App/ResearchView | ResearchTests | Формулы, изменения и корреляция |
| RES-05 | Core/Findings, Research | ResearchTests | Е-15, З3-4, доказательства и ZIP с масштабом |
| RES-06 | Protocols, Simulator/Vehicle | GuardTests, ResearchTests, StageFourTests | Эхо DID, NRC по блокам |
| RES-07 · З3-2 | Core/Research | ResearchTests, StageThreeTests, StageFourTests | Е-14, Е-15 |
| DTC-09 · З3-6 | App/Monitor, App/ResearchView | LiveTests, ResearchTests | Сравнение при безопасных условиях |
| DATA-06 | Core/Findings, Catalog | ResearchTests | experimental |
| GEN-07 | Core/Findings | ResearchTests | Фильтрация экспортируемого примера |
| SIM-03 | Simulator/Timeline, Server | StageThreeTests | Базовые сценарии |
| PERF-03 | App/LiveView | LiveTests | Avalonia.Headless |
| TEST-03 | tests, TestPorts | build check | Снимки двух языков, тем и разрешений |
| TEST-04 | Storage/Trace, ReleaseEvidence | build check | Аудит трасс Е-01…Е-16 |

## Этап 4

| Код | Реализация | Проверка | Статус |
|---|---|---|---|
| BAT-01 | Core/Battery, battery/fields | BatteryTests.E17LengthAndMissingFormula | Снимок, экспериментально |
| BAT-07 | Core/Battery | E20SupplyProtection, E20ChargeThroughWindow | Источники 12 В |
| SIM-03 | Simulator/Charging, battery/charging | BatteryTests.E20Physics | AC, DC и покой |
| BAT-02 | Core/Assessment, App/BatteryView | BatteryTests.E17RobustGroups | Медиана и MAD, пороги из данных |
| BAT-03 | Core/Assessment, App/BatteryView | BatteryTests.E17RobustGroups | Медиана и MAD, пороги из данных |
| BAT-04 | ChargeAnalysis, ChargeView | E18Capacity, E18Realtime | SOC BMS, два метода, погрешность |
| BAT-05 | ChargeAnalysis | E18Capacity | Ориентир на зарядке |
| BAT-06 | ChargeView, Storage/Energy | E17Window, E20Physics | Кривые, паузы, CDD |
| BAT-08 | EnergyRecord, EnergyHistory, Storage/Energy | E19History | Сводка и история без генерации отчёта |
| BAT-12 | data/battery/selftests.yaml, Core/SelfTests, Core/BatterySummary, App/StateView, Reports/Purchase | SelfTestTests.RealCarHasNoProblems, StatesOfOneCheck, NoAnswerIsNotAPass, TablesAreConsistent | По ответам машины из поездок, программа проверок не запускает |
| BAT-13 | data/battery/fields.yaml (EE15–EE18), Core/BatterySummary, App/HealthView | BatteryTests.StatesOfTheRealCar | 148,5 А·ч, 103 кВт·ч, 693 В из блока 0x1695 |
| BAT-14 | data/battery/states.yaml, Core/States, Storage/States, App/StateView, Reports/SessionProjection, Reports/Import | SelfTestTests.ComparesByteByByte, StatesAreStoredWithTheSession, AccelerationTests.StatesAreNotReadWhileMovingOrFromAnotherModule, BatteryTests.StatesOfTheRealCar | 122 известных DID, смысл значений не толкуется |
| TEST-01 | tools/Z001Diag.Build/TestParts | build.sh check | Набор тестов идёт семью процессами и ещё одним отдельно, результаты и покрытие объединяются |
| UI-02 | Workspace, Views | StageTwoWindow | Батарея и 12 В в полной проверке |

## Этап 5

| Требование | Код | Проверка | Статус |
|---|---|---|---|
| BAT-04, BAT-06 · З4-1 | ChargePoint, ChargeAnalysis, ChargeView | MissingSeries, E17Window, E20ChargeThroughWindow | Частичные отсчёты, SQLite, границы пропусков |
| BAT-06, SIM-03 · З4-2 | FindPauses, Charging | NoisyPauses, E20Physics, E18Capacity | AC/DC, шум, 45/120/150 с |
| BAT-03, BAT-04, SIM-03 · З4-3 | ChargeAnalysis, Charging, ChargeView | EstimatedNominal, IndependentNominal, E17Window, E18Realtime | Два отдельных сценария SOH |
| SAFE-05 · З4-4 | Connection, Extended, Workspace | SpeedFirst, E08AndE09, E14Physical | Скорость перед VIN, повторная активация |
| TEST-01 · З4-5 | LoopbackListeners, Server | TestPorts, ExchangeTests | Повтор bind, передача занятого порта |
| GEN-06, SIM-02 · З4-6 | Decoder, BatteryReader, sea.yaml | VoltageFormats, E17LengthAndMissingFormula | Гипотеза трёх байтов |
| UI-04 · З4-7 | Measurements, LiveView, BatteryView | ScalePrecision, E17Window | Ресурсы ru/en, точность масштаба |
| DATA-04 · З4-8 | DtcBook, FaultView, Commands | DictionaryTests | 4306 непроверенных P, признак ManualReview |
| SAFE-07 | AdbPolicy, AdbClient | ClosedTemplates, ExternalExecutable, IlSafetyTests | Шаблоны Г.3, лимиты и проверка сборок |
| SIM-05, ADB-01 | FakeAdb, Multimedia | E21Select | Явный выбор, отказы, отмена |
| ADB-02, ADB-03, SAFE-07 | Inspection, Privacy, Trace | E21Privacy | Два потока, маска serial, аудит |
| ADB-04, ADB-05 | VehicleValues, Multimedia, vhal.yaml | WheelComparison, E21SaveAndReopen, E11FullCheck | Экспериментальная сверка и автономное открытие |
| TEST-03, SAFE-07, DEP-01 | BoundaryTests, ReleaseEvidence | E21ActualArguments, check, publish | Контроль argv, сборок, архивов и архитектур |
| ADB-06, SAFE-07 | AdbPolicy, Adb/Requests, Adb/Backup, App/Multimedia | E21FullBackup, E21RootBackup, E21BrokenCopies, PartitionChoice, ClosedTemplates | Бэкап DHU без root и с root; на машине не проверен |
| ADB-04, З5-1 | VehicleValues, AdbClient, Multimedia | AospValues, E21SaveAndReopen | AOSP, очищенные фрагменты, источник кэша |
| ADB-03, З5-2 | Privacy | NamedLocation, E21Privacy, AospValues, E21SaveAndReopen | Маскирование отдельных полей координат и высоты |
| LIVE-05, З5-3 | LivePoll, Connection, Workspace | SpeedFirst | Продолжение наблюдения после остановки и чтения VIN |
| BAT-06, З5-4 | ChargeAnalysis | NoisyPauses | Причина перерыва зарядки по внутренним точкам |
| DATA-02, З5-5 | thresholds.yaml, sources.yaml, ChargeView | EstimatedNominal, IndependentNominal | Экспериментальное допущение проекта для напряжения NCM |
| UI-04, З5-6 | Multimedia | E21SaveAndReopen | Даты мультимедиа по языку интерфейса |
| RPT-04, RPT-05, ID-05 | Inspection, Reports/Integrity, Storage/Checks | E23Mileage, E11FullCheck, HazardsSessionsMotionAndOperationLifetime | Е-23, сверка пробега и факты SRS для отчёта |
| GEN-07 | Reports/SessionProjection, Disclosure, PersonalText, Multimedia | E22Projection, E21Privacy | Три уровня данных, обработка журналов, байты и JSONL. Файлы проверяются на шагах 9 и 11 |
| RPT-01, BAT-08, GEN-07 | Reports/Report, Render, App/ReportDialog | E22Files, E11FullCheck, E22Projection | HTML и PDF, два языка, три уровня |
| RPT-02 | Workspace, Views, BatteryView, EnergyHistory, CheckStorage | E24Filters, E19History, E12 | Библиотека, сравнение, пять рядов с пропусками |
| RPT-03, GEN-07 | Reports/Export, PortableRecords, App/ReportDialog, CLI export | E24Export, OfflineSupport, PortableAndPrivateLogs | ZIP, JSON, CSV, JSONL, pcapng, набор для ошибки |
| RPT-03 | SessionImport, PortableRecords.Read, Session.MarkImported | E24RejectArchive, E24Export | Проверки ZIP, схем, SQLite, новый ID и метка |
| RPT-03, TEST-03 | InspectionReplay, CLI replay --scope inspection | RoundTripTests.Verify, E11FullCheck, E24Export | Е-24, сравнение после импорта и повторное декодирование |
| PERF-02 | Inspection.Identify, Connection.IdentityCache | BatchTests, PerformanceTests.E25Latency | Проверка бюджета 180 с отдельно в artifacts/stage-6/PERF-02 |
| PERF-02, ID-02 | Inspection.Identify, DiagnosticChannel.Matches, TraceWriter.Unsupported | BatchTests.SameAsSingles, InconclusiveProbesFallBack, PerformanceTests.E25Latency | 55 блоков, 50 мс, 96,90 и 77,76 с, все DID |
| PERF-02, ID-02 | DiagnosticChannel.CanProbe, Connection.CanProbe | LateProbeTests.Late3SuppressesOnlyAffectedAddress | Задержка 1,5 с каждого третьего ответа, сравнение с одиночным опросом |
| PERF-04, REL-01 | Monitor, Recording, TraceWriter, TraceFile | E25PowerLoss, CompactTraceArchiveIsMaskedBeforeCompression | Ускоренная запись, прерывание транзакции, проверка позиции и аудит |
| PERF-01, PERF-03, PERF-05, REL-04 | StartupTests, LiveTests, ExchangeTests, WindowTests | E03Silent, E25Startup, E13Recording, TransportAdvice, LateAckAlivePendingNackAndNrc | Linux headless, независимый Е-27 у Приёмщика |
| UI-09, DOC-01…04 | Shell, docs/GUIDE.ru.md, docs/GUIDE.en.md, README, DEVELOPMENT | E26Guide, ResourceTests | Справка встроена в приложение, два языка и две темы |
| DEP-02 | installer/setup.iss, build.ps1 installer, verify.yml | InstallerTests.E26PerUser | Статическая проверка, компиляция и установка ожидают Windows |
| DEP-04, DEP-05 | LICENSE, .github, tools/history.py, ReleaseEvidence | history.json, SHA256SUMS, E26PerUser | Локальная проверка, workflow не запускался |
| TEST-03, DEP-01…05 | 1.0.0-rc.1, stage-6-rc1, RELEASE_NOTES.md | E-01-E-27.md, clean-1, clean-2, SHA256SUMS | Переносной выпуск для Е.2, независимый Е-27 и Windows отдельно |
| З5-4, BAT-06 | ChargeAnalysis.FindPauses | NoisyPauses, E18Realtime | Рассинхронизация пилота и тока на последнем опросе |

З6-1 / SAFE-05. Connection, Inspection, FaultReader, BatteryReader, Workspace. StageTwoWindow.E11FullCheck проверяет продолжение после паузы и повтор после запоздавшего E36E. StageOneTests.PeriodicLateRepliesDuringFullIdentification сверяет результаты с моделью.

Е-24. ReplayChannel воспроизводит отказ от групповых проб при отсутствии итогового ответа блока. Проверка в StageTwoWindow.E11FullCheck через RoundTripTests.Verify.

З6-2 / UI-04, RPT-01. Units.Format в Shell и Report. ReportTests.E22Files проверяет напряжение в двух языках на трёх уровнях.

DEP-01, DEP-05. 1.0.0-rc.2. Проверка архивов через build.sh publish и SHA256SUMS. Е-26 на Windows ожидает проверки.
