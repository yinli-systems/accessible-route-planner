using AccessCity.API.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StackExchange.Redis;
using Moq;

namespace AccessCity.Tests;

public sealed class ProductionConfigurationTests
{
    [Fact]
    public void AddWebServices_rejects_wildcard_hosts_outside_development()
    {
        var configuration = BuildConfiguration(
            ("AllowedHosts", "*"),
            ("Cors:AllowedOrigins:0", "https://app.example.com"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddWebServices(configuration, Environment("Production")));

        Assert.Contains("AllowedHosts", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddWebServices_rejects_empty_cors_allowlist_outside_development()
    {
        var configuration = BuildConfiguration(("AllowedHosts", "api.example.com"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddWebServices(configuration, Environment("Production")));

        Assert.Contains("Cors:AllowedOrigins", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddSecurity_rejects_short_production_jwt_key()
    {
        var configuration = BuildConfiguration(
            ("Jwt:Key", "too-short"),
            ("Jwt:Issuer", "AccessCity.API"),
            ("Jwt:Audience", "AccessCity.App"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddSecurity(configuration, Environment("Production")));

        Assert.Contains("at least 32 UTF-8 bytes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddInfrastructure_rejects_missing_production_redis()
    {
        var configuration = BuildConfiguration(
            ("ASPNETCORE_ENVIRONMENT", "Production"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddInfrastructure(configuration));

        Assert.Contains("ConnectionStrings:Redis", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AddInfrastructure_accepts_redis_environment_override()
    {
        var configuration = BuildConfiguration(
            ("ASPNETCORE_ENVIRONMENT", "Production"),
            ("REDIS_CONNECTION", "redis.internal:6379"));

        var services = new ServiceCollection().AddInfrastructure(configuration);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IConnectionMultiplexer));
    }

    [Fact]
    public void AddMessaging_rejects_loopback_kafka_in_production()
    {
        var configuration = BuildConfiguration(
            ("ASPNETCORE_ENVIRONMENT", "Production"),
            ("Messaging:UseKafka", "true"),
            ("Kafka:BootstrapServers", "localhost:9092"));

        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddMessaging(configuration));

        Assert.Contains("non-loopback Kafka:BootstrapServers", exception.Message, StringComparison.Ordinal);
    }

    private static IConfiguration BuildConfiguration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.ToDictionary(value => value.Key, value => (string?)value.Value))
            .Build();

    private static IWebHostEnvironment Environment(string name)
    {
        var environment = new Mock<IWebHostEnvironment>();
        environment.SetupGet(value => value.EnvironmentName).Returns(name);
        return environment.Object;
    }
}
