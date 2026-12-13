# Z001 Diag 0.3.0-rc.1 · stage-2-rc1

## Что проверить

1. Распакуйте ZIP нужной архитектуры, запустите App/Z001Diag.App.exe и подключитесь к демо. В «Обзоре» выберите «Полная проверка». На модели 2024 ожидаются 124 кода. Плитки открывают фильтры (UI-02, DTC-01…02).
2. Откройте «Ошибки», выберите BECM и P0AA6-1C, нажмите «Считать подробности». Ожидаются 16 980 км, сырой остаток FFFFABCD и счётчик 7. Проверьте формат 0AA61C, переключение языка и вид связи с молчащим WAM (DTC-03…05).
3. Сохраните заметку, повторите проверку, нажмите «Сравнить с прошлой». После отключения откройте сессию из библиотеки. История и сравнение относятся к одному VIN. Стирание недоступно, обратитесь к дилеру (DTC-06…08).
4. Примеры dtc --all, --details и --compare приведены в README. Запускайте отдельный симулятор после отключения встроенного. Трассы и базы содержат полные идентификаторы.
5. Для воспроизведения Е-01…Е-12 выполните ./build.sh check или ./build.ps1 check. Для поставки выполните ./build.sh publish. В artifacts/stage-2 находятся E-01-E-12.md, tests.trx, coverage.cobertura.xml, audit.json, screenshots, translation-sample.md и таблицы PE.

З1-1…З1-7 охватывают три разные причины повреждения транспорта, отображение адресов, локализацию сессий, очистку статуса, тестовые карты, имена профилей и поздние ответы. При задержке каждого третьего ответа проверены 15 чтений. Полная идентификация проверена с задержкой каждого 311-го ответа. Отдельно проверен неоднозначный NRC с одним повтором.

## Данные и ограничения

DATA-04 включает 9 533 описания OBDex и 5 312 подсказок длин DID из Polestar 4. Подсказки provisional принимаются только при совпадении числа полей и общей длины. Подтверждённых описаний Zeekr пока нет. Переводы машинные. manual_review означает дополнительную сверку Codex. Критерий не более 5 % смысловых ошибок подлежит независимой проверке по выборкам 100 и 30 строк.

PERF-02 на модели 2024 занял 220,13 с от запуска полной проверки после подключения до результата в Avalonia.Headless Release. Задержка 50 мс, 3 531 поле идентификации, 324 кода. VGM выдал 120, MGM 80, IEM 60, CEM 40, CDD 20. Детали не запрашивались. Превышение цели этапа 6 составляет 40,13 с. Для повторения задайте Z001_PERF абсолютным путём выходного файла и выполните dotnet test Z001Diag.slnx -c Release --filter FullyQualifiedName~E11FullCheck.

Проверки выполнены на Linux с симулятором. Запуск на Windows и автомобиле не проверялся. Параметры, исследование, батарея, ADB и отчёты остаются на следующих этапах.

## Нативные компоненты win-arm64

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
