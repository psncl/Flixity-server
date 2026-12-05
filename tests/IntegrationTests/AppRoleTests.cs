using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSubstitute;
using server.Common.Api;
using server.Common.Database;
using server.Features.Movies;

namespace IntegrationTests;

/// <summary>
/// <c>deploy/create-app-role.sql</c>, run as production runs it: with psql, as an admin that, like Azure's,
/// isn't a superuser but can create roles and owns the database, before the migrations.
/// </summary>
[Collection(DatabaseCollection.Name)]
public class AppRoleTests(DatabaseFixture database) : IAsyncLifetime
{
    private const string Database = "app_role_test";
    private const string Admin = "app_role_test_admin";
    private const string AdminPassword = "local-test-admin";
    private const string AppRole = "flixity_app";
    private const string AppPassword = "local-test-app";
    private const int CityId = 900_000_001;

    private static readonly string Script = Path.Combine(AppContext.BaseDirectory, "deploy", "create-app-role.sql");

    public async Task InitializeAsync()
    {
        await ExecuteAsync(database.ConnectionString,
            $"CREATE ROLE {Admin} LOGIN CREATEROLE PASSWORD '{AdminPassword}'",
            $"CREATE DATABASE {Database} OWNER {Admin}");

        await RunScriptAsync(AppPassword);

        await using var db = Context(Admin, AdminPassword);
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        // Roles belong to the whole server, so remove them as well as the database.
        await ExecuteAsync(database.ConnectionString,
            $"DROP DATABASE IF EXISTS {Database} WITH (FORCE)",
            $"DROP ROLE IF EXISTS {AppRole}",
            $"DROP ROLE IF EXISTS {Admin}");
    }

    [Fact]
    public async Task AppRole_RunsAFirstSearch_AndThenServesItSaved()
    {
        var movies = Substitute.For<IMovieInfoClient>();
        movies.FindMovieAsync(default!, default).ReturnsForAnyArgs(call => Movie(call.Arg<string>()));
        await using var api = Api(movies);
        var client = api.CreateClient();

        var first = await client.PostAsync($"/cities/{CityId}/search", null);
        movies.ClearReceivedCalls();
        var second = await client.PostAsync($"/cities/{CityId}/search", null);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        (await second.Content.ReadFromJsonAsync<SearchCityMoviesResponse>())!.Movies.Should().HaveCount(2);
        movies.ReceivedCalls().Should().BeEmpty("the second search is served from the saved result");
    }

    [Fact]
    public async Task AppRole_ReadsFeaturedCities()
    {
        await using var db = Context(AppRole, AppPassword);

        (await db.Cities.CountAsync(city => city.IsFeatured)).Should().Be(FeaturedCities.All.Length);
    }

    [Theory]
    [InlineData("""CREATE TABLE "Extra" ("Id" int)""")]
    [InlineData("""ALTER TABLE "Movies" ADD COLUMN "Extra" int""")]
    [InlineData("""DROP TABLE "FilmingLocations" """)]
    [InlineData("""TRUNCATE "Cities" CASCADE""")]
    public async Task AppRole_CannotChangeTheSchemaOrEmptyTables(string sql)
    {
        var change = () => ExecuteAsync(ConnectionString(AppRole, AppPassword), sql);

        (await change.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should()
            .Be(PostgresErrorCodes.InsufficientPrivilege);
    }

    [Fact]
    public async Task ScriptRunAgain_ChangesThePassword_AndKeepsAccess()
    {
        const string newPassword = "local-test-app-rotated";

        await RunScriptAsync(newPassword);

        await using var db = Context(AppRole, newPassword);
        (await db.Cities.AnyAsync()).Should().BeTrue();
        var oldPassword = () => ExecuteAsync(ConnectionString(AppRole, AppPassword), "SELECT 1");
        await oldPassword.Should().ThrowAsync<PostgresException>();
    }

    private Task RunScriptAsync(string appPassword) =>
        database.RunPsqlScriptAsync(Script, Database, Admin, AdminPassword, ("app_password", appPassword));

    private WebApplicationFactory<Program> Api(IMovieInfoClient movies) =>
        new ApiFactory(database).WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Database", ConnectionString(AppRole, AppPassword));
            builder.ConfigureTestServices(services =>
            {
                var geocoder = Substitute.For<ICityGeocoder>();
                geocoder.GetByIdAsync(default).ReturnsForAnyArgs(new CityInfo(CityId, "Testville", null, "Testland", "TL"));
                var llm = Substitute.For<IMovieInfoLlmClient>();
                llm.GetMoviesFilmedInAsync(default!).ReturnsForAnyArgs(
                    [new MovieSuggestion("A", 2000, "Blurb A"), new MovieSuggestion("B", 2000, "Blurb B")]);
                var siteIds = Substitute.For<IMovieSiteIdClient>();
                siteIds.FindSiteIdsAsync(default!, default).ReturnsForAnyArgs(
                    new Dictionary<string, MovieSiteIds>());

                services.AddSingleton(geocoder);
                services.AddSingleton(llm);
                services.AddSingleton(movies);
                services.AddSingleton(siteIds);
            });
        });

    private string ConnectionString(string user, string password) =>
        new NpgsqlConnectionStringBuilder(database.ConnectionString)
        {
            Database = Database,
            Username = user,
            Password = password,
            Pooling = false, // So that DisposeAsync can drop the database straight away
        }.ConnectionString;

    private AppDbContext Context(string user, string password) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionString(user, password)).Options);

    /// <summary>
    /// One command per statement: several in one command run as one transaction, which
    /// CREATE DATABASE and DROP DATABASE refuse.
    /// </summary>
    private static async Task ExecuteAsync(string connectionString, params string[] statements)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static MovieInfo Movie(string title) =>
        new($"tt-{title}", title, 2000, "Director", $"Plot {title}", "https://poster.test/1.jpg");
}
