using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Sehatak.Application.Interfaces.IPushNotification;
using Sehatak.Infrastructure.Data;

namespace Sehatak.API.Seeding;

/// <summary>
/// تشغيل: dotnet run --project Sehatak.API -- --seed --yes-wipe
/// بيمسح كل قواعد البيانات (المشتركة + قواعد المراكز) وبيعبّيها ببيانات تجريبية شاملة.
/// </summary>
public static class SeedRunner
{
    public const string DemoPassword = "Sehatak@2026";

    public static async Task RunAsync(string[] args, IConfiguration config)
    {
        var sharedConn = config.GetConnectionString("SharedDb")
            ?? throw new InvalidOperationException("ConnectionStrings:SharedDb is missing");
        var tenantTemplate = config.GetConnectionString("TenantDbTemplate")
            ?? throw new InvalidOperationException("ConnectionStrings:TenantDbTemplate is missing");

        var sb = new SqlConnectionStringBuilder(sharedConn);
        var ds = sb.DataSource.ToLowerInvariant();
        var isLocal = ds == "." || ds == "(local)" || ds.StartsWith("localhost") || ds.StartsWith("127.0.0.1") || ds.StartsWith("(localdb)");

        Console.WriteLine("=== Sehatak seeder ===");
        Console.WriteLine($"Server: {sb.DataSource}   Shared DB: {sb.InitialCatalog}");

        if (!args.Contains("--yes-wipe"))
        {
            Console.WriteLine("This will DELETE all data (shared DB + every sehatak_center_* database).");
            Console.WriteLine("Run again with:  --seed --yes-wipe");
            return;
        }
        if (!isLocal && !args.Contains("--allow-remote"))
        {
            Console.WriteLine("The server is not local. Add --allow-remote if you really want to wipe it.");
            return;
        }

        await WipeTenantDatabasesAsync(tenantTemplate);

        var sharedOptions = new DbContextOptionsBuilder<SharedDbContext>().UseSqlServer(sharedConn).Options;
        await using var shared = new SharedDbContext(sharedOptions);
        Console.WriteLine("Recreating shared database...");
        await shared.Database.EnsureDeletedAsync();
        await shared.Database.MigrateAsync();

        var pwdHash = BCrypt.Net.BCrypt.HashPassword(DemoPassword);
        var accounts = new StringBuilder();
        accounts.AppendLine("# حسابات التجربة (Sehatak)");
        accounts.AppendLine();
        accounts.AppendLine($"كلمة السر لكل الحسابات: `{DemoPassword}`");
        accounts.AppendLine();

        var centers = await SharedSeeder.SeedAsync(shared, pwdHash, accounts);

        var factory = new TenantDbContextFactory(config, new NullPush());
        foreach (var c in centers)
        {
            Console.WriteLine($"Seeding center {c.Id}: {c.Name} ...");
            await factory.CreateTenantDatabaseAsync(c.Id);
            await using var db = factory.CreateForCenter(c.Id);
            await TenantSeeder.SeedAsync(db, c, pwdHash, accounts);
        }

        var path = Path.Combine(Directory.GetCurrentDirectory(), "seed-accounts.md");
        await File.WriteAllTextAsync(path, accounts.ToString(), new UTF8Encoding(true));
        Console.WriteLine($"Done. Accounts written to: {path}");
    }

    private static async Task WipeTenantDatabasesAsync(string tenantTemplate)
    {
        var master = new SqlConnectionStringBuilder(tenantTemplate) { InitialCatalog = "master" };
        var names = new List<string>();
        await using var cn = new SqlConnection(master.ConnectionString);
        await cn.OpenAsync();

        await using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sys.databases WHERE name LIKE 'sehatak[_]center[_]%'";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) names.Add(r.GetString(0));
        }

        foreach (var n in names)
        {
            var safe = n.Replace("]", "]]");
            Console.WriteLine($"Dropping {n} ...");
            await using var drop = cn.CreateCommand();
            drop.CommandText = $"ALTER DATABASE [{safe}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{safe}];";
            await drop.ExecuteNonQueryAsync();
        }
    }

    private sealed class NullPush : IPushNotification
    {
        public Task<bool> SendAsync(string token, string title, string body, IDictionary<string, string>? data = null)
            => Task.FromResult(false);
    }
}
