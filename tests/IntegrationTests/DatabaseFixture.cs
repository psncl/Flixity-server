using Microsoft.EntityFrameworkCore;
using server.Common.Database;
using Testcontainers.PostgreSql;

namespace IntegrationTests;

/// <summary>One temporary Postgres container, with migrations applied, shared by all tests in the collection.</summary>
public class DatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public AppDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString).Options);

    /// <summary>
    /// Runs a SQL script with psql inside the container, over TCP so that the password is checked,
    /// as deploying does. Fails the test with psql's output if the script fails.
    /// </summary>
    public async Task RunPsqlScriptAsync(string scriptPath, string database, string user, string password,
        params (string Name, string Value)[] variables)
    {
        var target = "/tmp/" + Path.GetFileName(scriptPath);
        await _container.CopyAsync(await File.ReadAllBytesAsync(scriptPath), target);

        string[] command =
        [
            "env", $"PGPASSWORD={password}",
            "psql", "-h", "127.0.0.1", "-U", user, "-d", database, "-v", "ON_ERROR_STOP=1",
            ..variables.SelectMany(variable => new[] { "-v", $"{variable.Name}={variable.Value}" }),
            "-f", target,
        ];
        var result = await _container.ExecAsync(command);
        if (result.ExitCode != 0)
            throw new InvalidOperationException($"psql failed ({result.ExitCode}): {result.Stderr}{result.Stdout}");
    }

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();
}

[CollectionDefinition(Name)]
public class DatabaseCollection : ICollectionFixture<DatabaseFixture>
{
    public const string Name = "Database";
}
