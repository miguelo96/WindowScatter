using System.Runtime.CompilerServices;

namespace WindowScatter.Tests;

internal static class TestSetup
{
    [ModuleInitializer]
    internal static void Init() => Log.WriteToFile = false;
}
