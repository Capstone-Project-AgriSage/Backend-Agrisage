using Npgsql;

// Read-only report only. It cannot apply a migration, update a row or run arbitrary supplied SQL.
if (args.Length is not (2 or 3) || args.Length == 3 && args[2] != "--backup")
    throw new ArgumentException("Usage: AuditRunner <backend-root> <output-json> [--backup]");
var root = Path.GetFullPath(args[0]);
// Never fall back to Development settings or User Secrets: an absent override must fail closed.
var connectionString = Environment.GetEnvironmentVariable("CURRENCY_LOCAL_CONNECTION_STRING")
    ?? throw new InvalidOperationException("Set CURRENCY_LOCAL_CONNECTION_STRING to an explicit Local connection.");
var settings = new NpgsqlConnectionStringBuilder(connectionString);
if (settings.Host is not ("127.0.0.1" or "::1" or "localhost")
    || string.IsNullOrWhiteSpace(settings.Database))
    throw new InvalidOperationException("An explicit loopback connection with a database name is required.");
try
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    // Only the checked-in audit script is executable. Its permanent-table access is inside READ ONLY.
    var sql = await File.ReadAllTextAsync(Path.Combine(root, "scripts/currency/audit.sql"));
    var transactionStart = sql.IndexOf("BEGIN TRANSACTION", StringComparison.Ordinal);
    if (transactionStart < 0) throw new InvalidOperationException("Read-only transaction is required.");
    // Npgsql sends multiple statements as one batch. Create the temporary report table first so
    // PostgreSQL sees SET TRANSACTION READ ONLY before any query in the following transaction.
    await using (var setup = new NpgsqlCommand(sql[..transactionStart], connection))
        await setup.ExecuteNonQueryAsync();
    await using var command = new NpgsqlCommand(sql[transactionStart..], connection) { CommandTimeout = 120 };
    var report = (string?)await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("No audit result.");
    await File.WriteAllTextAsync(Path.GetFullPath(args[1]), report);
    Console.WriteLine("Read-only audit written successfully; no persistent records were changed.");
    if (args.Length == 3)
    {
        // pg_dump is read-only on the source; credentials travel through environment variables.
        var folder = Path.GetDirectoryName(Path.GetFullPath(args[1]))!;
        var backupName = $"local-source-{DateTimeOffset.UtcNow:yyyyMMddTHHmmssfffffffZ}-{Guid.NewGuid():N}.dump";
        if (File.Exists(Path.Combine(folder, backupName))) throw new IOException("Refusing to overwrite an existing backup.");
        var process = new System.Diagnostics.ProcessStartInfo("docker") { UseShellExecute = false };
        foreach (var arg in new[] { "run","--rm","-e","PGHOST","-e","PGPORT","-e","PGDATABASE","-e","PGUSER","-e","PGPASSWORD","-e","PGSSLMODE",
            "-v",folder+":/backup","mirror.gcr.io/library/postgres:17-alpine","pg_dump","-Fc","--no-owner","--no-privileges","-f","/backup/" + backupName })
            process.ArgumentList.Add(arg);
        process.Environment["PGHOST"] = "host.docker.internal"; // Docker reaches the verified Local host port.
        process.Environment["PGPORT"] = settings.Port.ToString();
        process.Environment["PGDATABASE"] = settings.Database;
        process.Environment["PGUSER"] = settings.Username;
        process.Environment["PGPASSWORD"] = settings.Password;
        process.Environment["PGSSLMODE"] = settings.SslMode.ToString().ToLowerInvariant();
        using var dump = System.Diagnostics.Process.Start(process)!;
        await dump.WaitForExitAsync();
        if (dump.ExitCode != 0) throw new InvalidOperationException("Read-only pg_dump failed.");
        Console.WriteLine($"Local backup saved as {backupName}; no source data changed.");
    }
}
catch (Exception exception)
{
    // Avoid provider exceptions exposing connection details or customer data in console logs.
    Console.Error.WriteLine($"Audit failed ({exception.GetType().Name}); no cleanup or migration was attempted.");
    if (exception is PostgresException postgres)
        Console.Error.WriteLine($"SQLSTATE={postgres.SqlState}; position={postgres.Position}; column={postgres.ColumnName}");
    Environment.ExitCode = 1;
}
