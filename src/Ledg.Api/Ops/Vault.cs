using System.Diagnostics;

namespace Ledg.Api.Ops;

/// <summary>Where copies are kept, away from the database. Names are write-once: nothing is replaced.</summary>
public interface IVault
{
    Task Put(string name, string file);
    /// <summary>Names under a folder, such as "objects/&lt;entity&gt;/&lt;id&gt;.age".</summary>
    Task<IReadOnlyList<string>> List(string folder);
    Task Get(string name, string file);
}

public static class Vault
{
    /// <summary>"remote:path" is an rclone remote (any off-site provider); anything else is a folder.</summary>
    public static IVault Open(string target)
        => target.IndexOf(':') > 1 ? new RcloneVault(target.TrimEnd('/')) : new DirectoryVault(target);

    internal static string Safe(string name)
        => name.Length == 0 || name.StartsWith('/') || name.Split('/', '\\').Contains("..") || name.Contains(':')
            ? throw new ArgumentException("Not a vault name: " + name) : name;
}

public sealed class DirectoryVault(string root) : IVault
{
    private string Full(string name) => Path.Combine(root, Vault.Safe(name));

    public async Task Put(string name, string file)
    {
        var target = Full(name);
        if (File.Exists(target))
        {
            var (stored, offered) = (await File.ReadAllBytesAsync(target), await File.ReadAllBytesAsync(file));
            if (!stored.SequenceEqual(offered))
                throw new IOException($"{name} is already stored with different content.");
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(file, target + ".part", overwrite: true);
        File.Move(target + ".part", target);
    }

    public Task<IReadOnlyList<string>> List(string folder)
    {
        var path = Full(folder);
        IReadOnlyList<string> names = Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith(".part"))
                .Select(f => folder + "/" + Path.GetRelativePath(path, f).Replace('\\', '/')).Order().ToList()
            : [];
        return Task.FromResult(names);
    }

    public Task Get(string name, string file) { File.Copy(Full(name), file, overwrite: true); return Task.CompletedTask; }
}

/// <summary>Any provider rclone knows, configured by its RCLONE_CONFIG_* variables.</summary>
public sealed class RcloneVault(string remote) : IVault
{
    public async Task Put(string name, string file)
        // a key limited to one bucket may not create buckets, and rclone otherwise tries to before the first upload
        => await Tool.Run("rclone", ["copyto", "--immutable", "--s3-no-check-bucket", file, $"{remote}/{Vault.Safe(name)}"]);

    public async Task<IReadOnlyList<string>> List(string folder)
    {
        // a folder that does not exist yet is empty (exit code 3), anything else is a failure
        var output = await Tool.Run("rclone", ["lsf", "-R", "--files-only", $"{remote}/{Vault.Safe(folder)}"], allowedExit: 3);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => folder + "/" + n).Order().ToList();
    }

    public async Task Get(string name, string file) => await Tool.Run("rclone", ["copyto", $"{remote}/{Vault.Safe(name)}", file]);
}

/// <summary>An outside program. Secrets go in environment variables, never in arguments.</summary>
public static class Tool
{
    public static async Task<string> Run(string program, IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null, int? allowedExit = null)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        foreach (var (key, value) in environment ?? new Dictionary<string, string>()) start.Environment[key] = value;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start " + program);
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0 && process.ExitCode != allowedExit)
            throw new InvalidOperationException($"{program} failed ({process.ExitCode}): {(await error).Trim()}");
        return await output;
    }
}
