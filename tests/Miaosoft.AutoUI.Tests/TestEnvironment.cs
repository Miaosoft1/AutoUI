namespace Miaosoft.AutoUI.Tests;

[TestClass]
public sealed class TestEnvironment
{
    private static string? _temporary;
    private static string? _oldTemp;
    private static string? _oldTmp;
    [AssemblyInitialize]
    public static void Initialize(TestContext _)
    {
        _oldTemp = Environment.GetEnvironmentVariable("TEMP");
        _oldTmp = Environment.GetEnvironmentVariable("TMP");
        _temporary = Path.Combine(AppContext.BaseDirectory, "test-temp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_temporary);
        Environment.SetEnvironmentVariable("TEMP", _temporary);
        Environment.SetEnvironmentVariable("TMP", _temporary);
    }
    [AssemblyCleanup]
    public static void Cleanup()
    {
        Environment.SetEnvironmentVariable("TEMP", _oldTemp);
        Environment.SetEnvironmentVariable("TMP", _oldTmp);
        if (_temporary is not null) Directory.Delete(_temporary, true);
    }
}
