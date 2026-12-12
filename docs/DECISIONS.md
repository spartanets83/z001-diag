# Решения

- **ARCH-01. Avalonia 12.x.** ScottPlot.Avalonia 5.1.59 объявляет зависимости Avalonia и Avalonia.Skia от 12.0.0 для .NET 10. Avalonia.Headless.XUnit 12.2.1 поддерживает .NET 10 и xUnit v3 3.2.2. CommunityToolkit.Mvvm используется независимо от оконного фреймворка. Пакеты интерфейса подключаются с первым окном на этапе 1. [ScottPlot.Avalonia](https://www.nuget.org/packages/ScottPlot.Avalonia/5.1.59#dependencies-body-tab) · [Avalonia.Headless.XUnit](https://www.nuget.org/packages/Avalonia.Headless.XUnit/12.2.1#dependencies-body-tab)
- **DEP-01. Самодостаточная публикация в каталоги.** CLI и симулятор получают отдельные каталоги с исполняемыми файлами и зависимостями. Оба входят в ZIP выпуска Windows. Linux x64 служит для проверок.
