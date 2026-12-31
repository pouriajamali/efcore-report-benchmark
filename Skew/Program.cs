using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 1 || !OperatingSystem.IsWindows())
    throw new ArgumentException("Use run-skew.ps1 on Windows.");
var output = new DirectoryInfo(args[0]);
if (!Guid.TryParseExact(output.Name, "N", out _) || !output.Exists || output.EnumerateFileSystemInfos().Any())
    throw new ArgumentException("Expected a fresh run directory named with a GUID.");
var db = "Sales_" + output.Name;
var connection = new SqlConnectionStringBuilder
{
    DataSource = @"(localdb)\ReportSkew_" + output.Name, InitialCatalog = "master",
    IntegratedSecurity = true, TrustServerCertificate = true, Pooling = false
};
string PathInRun(string file) => Path.Combine(output.FullName, file);
string FileLiteral(string ext) => PathInRun("Sales." + ext).Replace("'", "''");
await using (var master = new SqlConnection(connection.ConnectionString))
{
    await master.OpenAsync();
    await Execute(master, $"""
        CREATE DATABASE [{db}] ON PRIMARY (NAME=N'Sales',FILENAME=N'{FileLiteral("mdf")}',SIZE=128MB)
        LOG ON (NAME=N'SalesLog',FILENAME=N'{FileLiteral("ldf")}',SIZE=128MB)
        """);
}
connection.InitialCatalog = db;
await using var sql = new SqlConnection(connection.ConnectionString);
await sql.OpenAsync();
await Execute(sql, """
    ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL=150;
    ALTER DATABASE SCOPED CONFIGURATION SET MAXDOP=1;
    ALTER DATABASE CURRENT SET AUTO_UPDATE_STATISTICS OFF;
    """);
await Execute(sql, File.ReadAllText(Path.Combine(output.Parent!.Parent!.FullName, "Skew", "seed.sql")));

// Validate every customer, including customers outside the timed lists.
var oracle = Enumerable.Range(1, 10100).ToDictionary(id => id, Expected);
await using (var check = new SqlCommand("""
    SELECT CustomerId, COUNT_BIG(*), SUM(CONVERT(bigint,Paid)),
           SUM(CASE WHEN Paid=1 THEN AmountMinor ELSE 0 END)
    FROM dbo.Sales GROUP BY CustomerId ORDER BY CustomerId
    """, sql))
await using (var reader = await check.ExecuteReaderAsync())
{
    foreach (var (id, expected) in oracle.OrderBy(pair => pair.Key))
        if (!await reader.ReadAsync() || reader.GetInt32(0) != id
            || reader.GetInt64(1) != (id <= 100 ? 9000 : 10)
            || reader.GetInt64(2) != expected.PaidCount || reader.GetInt64(3) != expected.Total)
            throw new InvalidDataException($"Seed mismatch at customer {id}");
    if (await reader.ReadAsync()) throw new InvalidDataException("Unexpected customer.");
}

var modes = new[] { ParameterTranslationMode.MultipleParameters, ParameterTranslationMode.Parameter,
                    ParameterTranslationMode.Constant };
var contexts = modes.ToDictionary(mode => mode, mode => new SalesDb(
    new DbContextOptionsBuilder<SalesDb>().UseSqlServer(sql, config =>
        config.UseParameterizedCollectionMode(mode).CommandTimeout(90)).Options));
var cases = (from first in new[] { 1, 101 }
             from size in new[] { 1, 5, 50 }
             from mode in modes
             select new Case(first, size, mode)).ToArray();
var expectedRows = cases.ToDictionary(c => c, c => c.Ids.Select(id => oracle[id]).ToArray());
var queries = cases.ToDictionary(c => c, c => Report(contexts[c.Mode], c.Ids, c.Name));
var samples = new List<Sample>();
var plans = new List<object>();
const int seed = 8471;
var rng = new Random(seed);
for (int round = 1; round <= 3; round++)
{
    await Execute(sql, "ALTER DATABASE SCOPED CONFIGURATION CLEAR PROCEDURE_CACHE;");
    for (int iteration = -3; iteration < 10; iteration++)
    foreach (var c in cases.OrderBy(_ => rng.Next()))
    {
        long start = Stopwatch.GetTimestamp();
        var rows = await queries[c].ToListAsync();
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (!expectedRows[c].SequenceEqual(rows)) throw new InvalidDataException(c.Name);
        if (iteration >= 0)
            samples.Add(new(c.Name, round, iteration, ms, rows.Count, rows.Sum(r => r.PaidCount),
                            rows.Sum(r => r.Total), Fingerprint(rows)));
    }
    Console.WriteLine($"Round {round}: {samples.Count} validated timed queries so far.");
}

// Repeat each fixed statement with the same EF translation and parameters, outside timing.
XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
foreach (var c in cases)
{
    await using var cmd = queries[c].CreateDbCommand();
    var count = cmd.Parameters.Count;
    bool json = cmd.CommandText.Contains("OPENJSON", StringComparison.OrdinalIgnoreCase);
    if (c.Mode switch {
        ParameterTranslationMode.Parameter => count != 1 || !json,
        ParameterTranslationMode.MultipleParameters => count < c.Size || json,
        _ => count != 0 || json
    }) throw new InvalidDataException("Unexpected SQL shape for " + c.Name);
    await Execute(sql, "SET STATISTICS XML ON;");
    var diagnostic = new List<Row>();
    string? xml = null;
    await using (var r = await cmd.ExecuteReaderAsync())
    {
        while (await r.ReadAsync()) diagnostic.Add(new(r.GetInt32(0), r.GetInt64(1), r.GetInt64(2)));
        if (await r.NextResultAsync() && r.FieldCount == 1 && await r.ReadAsync()) xml = r.GetString(0);
    }
    await Execute(sql, "SET STATISTICS XML OFF;");
    if (!expectedRows[c].SequenceEqual(diagnostic) || xml is null)
        throw new InvalidDataException("Diagnostic execution failed for " + c.Name);
    var operators = XDocument.Parse(xml).Descendants(ns + "RelOp").ToArray();
    var access = operators.Single(op => op.Element(ns + "IndexScan")?.Element(ns + "Object")
                                    ?.Attribute("Table")?.Value == "[Sales]");
    var actual = access.Element(ns + "RunTimeInformation")!.Elements(ns + "RunTimeCountersPerThread");
    var file = c.Name + ".sqlplan";
    File.WriteAllText(PathInRun(file), xml);
    plans.Add(new {
        c.Name, c.Band, c.Size, Mode = c.Mode.ToString(), File = file, ParameterCount = count,
        Access = (string?)access.Attribute("PhysicalOp"),
        EstimatedRowsPerExecution = (double)access.Attribute("EstimateRows")!,
        Executions = actual.Sum(a => (long)a.Attribute("ActualExecutions")!),
        ActualRows = actual.Sum(a => (long)a.Attribute("ActualRows")!),
        Operators = operators.GroupBy(op => (string)op.Attribute("PhysicalOp")!)
                             .ToDictionary(group => group.Key, group => group.Count()),
        ResultSha256 = Fingerprint(diagnostic)
    });
}
var summary = samples.GroupBy(s => s.Name).Select(group => {
    var t = group.Select(s => s.Ms).Order().ToArray();
    return new { Name = group.Key, N = t.Length, MinMs = t.First(), MedianMs = (t[14] + t[15]) / 2,
                 P95Ms = t[28], MaxMs = t.Last() };
}).OrderBy(s => s.Name);
var report = new {
    Version = "0.2.0", Sql = sql.ServerVersion, Runtime = RuntimeInformation.FrameworkDescription,
    EF = typeof(DbContext).Assembly.GetName().Version!.ToString(), Seed = seed, Customers = oracle.Count,
    Sales = 1000000, Paid = oracle.Values.Sum(row => row.PaidCount), WarmupsPerRound = 3,
    Samples = samples, Summary = summary, Plans = plans
};
File.WriteAllText(PathInRun("skew.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
foreach (var context in contexts.Values) await context.DisposeAsync();
Console.WriteLine($"{samples.Count} validated observations and {plans.Count} actual plans.");

static async Task Execute(SqlConnection sql, string query)
{
    await using var cmd = new SqlCommand(query, sql) { CommandTimeout = 180 };
    await cmd.ExecuteNonQueryAsync();
}

static IQueryable<Row> Report(SalesDb db, int[] ids, string label) =>
    db.Sales.TagWith(label).Where(s => s.Paid && ids.Contains(s.CustomerId))
      .GroupBy(s => s.CustomerId).OrderBy(g => g.Key)
      .Select(g => new Row(g.Key, g.LongCount(), g.Sum(s => s.AmountMinor)));

static Row Expected(int id)
{
    int start = id <= 100 ? (id - 1) * 9000 : 900000 + (id - 101) * 10;
    int length = id <= 100 ? 9000 : 10;
    long amount = 0;
    for (int i = 0; i < length; i++)
        if (i % 10 != 0) amount += 100 + ((start + i) * 37L + 17) % 1000000;
    return new Row(id, length / 10 * 9, amount);
}

static string Fingerprint(IEnumerable<Row> rows) =>
    Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(
        string.Join(';', rows.Select(r => $"{r.Id}:{r.PaidCount}:{r.Total}")))));

record Case(int First, int Size, ParameterTranslationMode Mode)
{
    public string Band => First == 1 ? "large" : "small";
    public string Name => $"{Band}_{Size}_{Mode}";
    public int[] Ids => Enumerable.Range(First, Size).ToArray();
}
record Sample(string Name, int Round, int Iteration, double Ms, int Groups, long PaidCount, long Total, string ResultSha256);
record Row(int Id, long PaidCount, long Total);
record Sale(int Id, int CustomerId, long AmountMinor, bool Paid);
sealed class SalesDb(DbContextOptions<SalesDb> options) : DbContext(options)
{
    public DbSet<Sale> Sales => Set<Sale>();
}
