using AccessCity.API.Configuration;
using AccessCity.API.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;

namespace AccessCity.Tests;

public class PostgresConnectionStringResolverTests
{
    [Fact]
    public void Resolve_UsesPooledDatabaseUrlByDefault()
    {
        var configuration = BuildConfiguration();

        var resolved = PostgresConnectionStringResolver.Resolve(
            configuration,
            new PostgresOptions { MaxPoolSize = 20 });

        var builder = new NpgsqlConnectionStringBuilder(resolved);
        Assert.Equal("accesscity-postgres-rw-pooler", builder.Host);
        Assert.Equal(20, builder.MaxPoolSize);
    }

    [Fact]
    public void Resolve_UsesDirectDatabaseUrlWhenRequested()
    {
        var configuration = BuildConfiguration();

        var resolved = PostgresConnectionStringResolver.Resolve(
            configuration,
            new PostgresOptions { UseDirectDatabaseUrl = true, MaxPoolSize = 5 });

        var builder = new NpgsqlConnectionStringBuilder(resolved);
        Assert.Equal("accesscity-postgres-rw", builder.Host);
        Assert.Equal(5, builder.MaxPoolSize);
    }

    [Fact]
    public void IsDevelopmentPlaceholder_only_matches_repository_compose_credentials()
    {
        Assert.True(PostgresConnectionStringResolver.IsDevelopmentPlaceholder(
            "Host=db;Port=5432;Database=accesscitydb;Username=accesscity;Password=accesscity123"));
        Assert.False(PostgresConnectionStringResolver.IsDevelopmentPlaceholder(
            "Host=accesscity-postgres-rw;Port=5432;Database=accesscitydb;Username=accesscity;Password=accesscity123"));
        Assert.False(PostgresConnectionStringResolver.IsDevelopmentPlaceholder(
            "Host=db;Port=5432;Database=accesscitydb;Username=accesscity;Password=production-secret"));
    }

    [Fact]
    public void AddDatabase_rejects_compose_fallback_outside_development()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=db;Port=5432;Database=accesscitydb;Username=accesscity;Password=accesscity123"
            })
            .Build();
        var environment = new Mock<IWebHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns("Production");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddDatabase(configuration, environment.Object));

        Assert.Contains("cannot be used outside Development", exception.Message, StringComparison.Ordinal);
    }

    private static IConfiguration BuildConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["DATABASE_URL"] = "postgresql://accesscity:secret@accesscity-postgres-rw-pooler:5432/accesscitydb?sslmode=disable",
                ["DIRECT_DATABASE_URL"] = "postgresql://accesscity:secret@accesscity-postgres-rw:5432/accesscitydb?sslmode=require"
            })
            .Build();
}
