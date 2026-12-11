using Ledg.Migrations;
using Npgsql;

namespace Ledg.Api.Ops;

/// <summary>
/// Operator and scheduled commands: "dotnet Ledg.Api.dll job nightly" and the rest. Settings are environment variables,
/// listed in docs/operations/RESTORE_RUNBOOK.md. Exit code 0 means everything asked for was done and checked.
/// </summary>
public static class OpsCommand
{
    private static readonly string[] Verbs = ["job", "restore", "restore-documents", "verify", "export", "import", "evidence", "relink-user"];

    public static bool Handles(string[] args) => args.Length > 0 && Verbs.Contains(args[0]);

    private static string? Optional(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
    private static string Required(string name) => Optional(name) ?? throw new InvalidOperationException(name + " is not set");
    private static string Argument(string[] args, int i, string usage) => args.Length > i ? args[i] : throw new InvalidOperationException("usage: " + usage);

    private static IDocumentStore? Store()
        => Optional("LEDG_STORAGE_URL") is { } url && Optional("LEDG_STORAGE_SERVICE_KEY") is { } key
            ? new SupabaseDocumentStore(new HttpClient { Timeout = TimeSpan.FromMinutes(5) }, url, key, Optional("LEDG_STORAGE_BUCKET") ?? "ledg-documents")
            : null;

    private static IDocumentStore NeedStore() => Store() ?? throw new InvalidOperationException("LEDG_STORAGE_URL and LEDG_STORAGE_SERVICE_KEY are not set");

    private static IEmailSender? Mail()
        => Optional("LEDG_SMTP_HOST") is { } host
            ? new SmtpEmailSender(host, int.Parse(Optional("LEDG_SMTP_PORT") ?? "587"), Optional("LEDG_SMTP_USER"),
                Optional("LEDG_SMTP_PASSWORD"), Required("LEDG_SMTP_FROM"))
            : null;

    public static async Task<int> Run(string[] args)
    {
        try { return await Dispatch(args); }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static async Task<int> Dispatch(string[] args)
    {
        // import and restore write into a target named separately, so a restore cannot land on the live database by habit
        if (args[0] is "restore" or "import")
        {
            var target = Required("LEDG_RESTORE_CONNECTION");
            if (args[0] == "import")
            {
                await FullExport.Import(target, Argument(args, 1, "import <file.zip>"), Store());
                Console.WriteLine("Imported and verified.");
                return 0;
            }
            var vaultToRead = Vault.Open(Required("LEDG_VAULT"));
            var restored = await Restore.Database(target, vaultToRead,
                Argument(args, 1, "restore <age-key-file> [dumps/name.dump.age]"), args.Length > 2 ? args[2] : null);
            Console.WriteLine("Restored " + restored);
            await using var into = NpgsqlDataSource.Create(target);
            return Print(await Restore.Check(into, vaultToRead));
        }

        var connection = Optional("LEDG_OPS_CONNECTION") ?? Required("LEDG_MIGRATOR_CONNECTION");
        if (args[0] == "relink-user")
        {
            await Provisioning.RelinkAsync(connection, Argument(args, 1, "relink-user <email or old ID> <new ID>"), Required("LEDG_AUTH_ISSUER"),
                Argument(args, 2, "relink-user <email or old ID> <new ID>"));
            Console.WriteLine("Linked.");
            return 0;
        }
        await using var db = NpgsqlDataSource.Create(connection);
        var vault = Optional("LEDG_VAULT") is { } at ? Vault.Open(at) : null;
        IVault NeedVault() => vault ?? throw new InvalidOperationException("LEDG_VAULT is not set");
        switch (args[0])
        {
            case "verify":
                return Print(await Restore.Check(db, vault));
            case "export":
                await FullExport.Write(connection, Store(), Argument(args, 1, "export <file.zip>"));
                Console.WriteLine("Exported.");
                return 0;
            case "evidence":
                return await Restore.Evidence(db, NeedVault(), Argument(args, 1, "evidence <file.zip>")) ? 0 : 1;
            case "restore-documents":
                var count = await Restore.Documents(db, NeedStore(), NeedVault(), Argument(args, 1, "restore-documents <age-key-file>"));
                Console.WriteLine($"{count} documents put back.");
                return 0;
            default:
                var job = Argument(args, 1, "job nightly|check");
                if (job == "backup")   // a dump on demand, before a release: the nightly one runs only once a day
                {
                    var moment = DateTimeOffset.UtcNow;
                    await Jobs.Once(db, "backup", moment.ToString("O"), async () =>
                        await DatabaseDump.Run(connection, Vault.Open(Required("LEDG_VAULT")), new AgeCipher(Required("LEDG_BACKUP_RECIPIENT")), moment));
                    Console.WriteLine("Backed up.");
                    return 0;
                }
                if (job is not ("nightly" or "check")) throw new InvalidOperationException("usage: job nightly|check|backup");
                return await Scheduled(db, connection, job == "nightly");
        }
    }

    private static int Print((bool Ok, string Report) result)
    {
        Console.WriteLine(result.Report);
        Console.WriteLine(result.Ok ? "VERIFIED" : "VERIFICATION FAILED");
        return result.Ok ? 0 : 1;
    }

    private static async Task<int> Scheduled(NpgsqlDataSource db, string connection, bool nightly)
    {
        var mail = Mail();
        var to = Optional("LEDG_ALERT_TO");
        var now = DateTimeOffset.UtcNow;
        var ok = true;
        try
        {
            if (nightly)
            {
                var today = now.ToString("yyyy-MM-dd");
                var moment = now.ToString("O");   // copies that skip what is already there may run any number of times
                ok &= await Step("backup", today, async () =>
                    await DatabaseDump.Run(connection, Vault.Open(Required("LEDG_VAULT")), new AgeCipher(Required("LEDG_BACKUP_RECIPIENT")), now));
                ok &= await Step("objects", moment, async () =>
                {
                    if (Store() is not { } store)
                    {
                        await using var conn = await db.OpenConnectionAsync();
                        return (await ObjectCopy.Attached(conn)).Count == 0 ? "no documents"
                            : throw new InvalidOperationException("There are documents and document storage is not configured.");
                    }
                    return $"{await ObjectCopy.Run(db, store, Vault.Open(Required("LEDG_VAULT")), new AgeCipher(Required("LEDG_BACKUP_RECIPIENT")))} copied";
                });
                ok &= await Step("digests", moment, () => Digests.Nightly(db, Vault.Open(Required("LEDG_VAULT")), now));
            }
            var limit = long.Parse(Optional("LEDG_DB_SIZE_LIMIT_MB") ?? "500") * 1048576;
            var alarms = await Alarms.Check(db, limit, DateTimeOffset.UtcNow);
            foreach (var alarm in alarms) Console.Error.WriteLine($"ALARM {alarm.Key}: {alarm.Text}");
            ok &= alarms.Count == 0;
            if (alarms.Count > 0)
            {
                if (mail is null || to is null) Console.Error.WriteLine("No mail server or LEDG_ALERT_TO set: nothing was sent.");
                else await Alarms.Send(db, alarms, mail, to, now);
            }
        }
        catch (Exception e)
        {
            // most likely the database cannot be reached (paused or down), so nothing can be recorded in it
            Console.Error.WriteLine("The job could not run: " + e.Message);
            if (mail is not null && to is not null) await mail.Send(to, "Ledg.io alarm: job could not run", e.Message);
            return 1;
        }
        // a dead man's switch: an outside monitor raises the alarm when this stops arriving
        if (ok && Optional("LEDG_HEARTBEAT_URL") is { } heartbeat)
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            (await client.GetAsync(heartbeat)).EnsureSuccessStatusCode();
        }
        return ok ? 0 : 1;

        async Task<bool> Step(string name, string key, Func<Task<string>> work)
        {
            try
            {
                var ran = await Jobs.Once(db, name, key, async () =>
                {
                    var detail = await work();
                    Console.WriteLine($"{name}: {detail}");
                    return detail;
                });
                if (!ran) Console.WriteLine($"{name}: already done for {key}");
                return true;
            }
            catch (Exception e)   // if the database itself is gone, the alarm check below fails and says so
            {
                Console.Error.WriteLine($"{name} failed: {e.Message}");
                return false;
            }
        }
    }
}
