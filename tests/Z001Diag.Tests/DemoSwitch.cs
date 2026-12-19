using System.Runtime.CompilerServices;
using Z001Diag.App;

namespace Z001Diag.Tests;

// Stage 7: the program has no demo; automated tests still drive the built-in simulator connection.
internal static class DemoSwitch
{
    [ModuleInitializer]
    internal static void Enable() => Workspace.AllowDemo = true;
}
