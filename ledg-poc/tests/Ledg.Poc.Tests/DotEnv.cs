using System.Runtime.CompilerServices;

namespace Ledg.Poc.Tests;

/// Loads ledg-poc/.env into this test process (values already set in the real environment are NOT overridden,
/// but nothing outside this process is read or written). Runs once before any test.
internal static class DotEnv
{
    [ModuleInitializer]
    internal static void Load()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, ".env"))) dir = dir.Parent;
        if (dir == null) return;
        foreach (var raw in File.ReadAllLines(Path.Combine(dir.FullName, ".env")))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var i = line.IndexOf('=');
            if (i <= 0) continue;
            var key = line[..i].Trim(); var val = line[(i + 1)..].Trim().Trim('"');
            if (val.Length > 0 && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(key)))
                Environment.SetEnvironmentVariable(key, val);
        }
    }
}
