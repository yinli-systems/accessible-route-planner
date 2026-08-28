using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.IdentityModel.Tokens.Jwt;
using AccessCity.API.Configuration;
using AccessCity.API.Data;
using AccessCity.API.Models.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace AccessCity.Tests;

public class AccessCityApiFactory : WebApplicationFactory<Program>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
    private static readonly SemaphoreSlim AdminRoleLock = new(1, 1);

    private readonly SemaphoreSlim _importLock = new(1, 1);
    private bool _osmImported;

    public AccessCityApiFactory()
    {
        Environment.SetEnvironmentVariable("DOTNET_USE_POLLING_FILE_WATCHER", "1");
        Environment.SetEnvironmentVariable("DOTNET_HOST_FACTORY_RESOLVER_DEFAULT_TIMEOUT_IN_SECONDS", "60");
        EnvironmentBootstrap.LoadRepoRootDotEnv();

        var configuration = new ConfigurationBuilder()
            .SetBasePath(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../AccessCity.API")))
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        ConnectionString = ResolveHostTestConnectionString(configuration);
        OsmFixturePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Fixtures", "test-network.osm"));

        ResetDatabaseState();
    }

    public string ConnectionString { get; }
    public string OsmFixturePath { get; }

    public new HttpClient CreateClient()
    {
        return base.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = false
        });
    }

    public new HttpClient CreateClient(WebApplicationFactoryClientOptions options)
    {
        options.HandleCookies = false;
        return base.CreateClient(options);
    }

    public HttpClient CreateWebClient()
    {
        return base.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true
        });
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Prefer the host environment over a leaked process ASPNETCORE_ENVIRONMENT
                // (for example a Production container). Loopback OSRM stubs are valid here.
                ["ASPNETCORE_ENVIRONMENT"] = "Development",
                ["DOTNET_ENVIRONMENT"] = "Development",
                ["DATABASE_URL"] = string.Empty,
                ["Postgres:ConnectionString"] = ConnectionString,
                ["Postgres:AutoMigrate"] = "true",
                ["Messaging:UseKafka"] = "false",
                ["OsmImport:FilePath"] = OsmFixturePath,
                ["OsmImport:ImportOnStartup"] = "false",
                ["OsmImport:ReplaceExisting"] = "true",
                ["ExternalApis:Overpass:RealtimeHazardsEnabled"] = "false",
                ["ExternalApis:Overpass:HazardFetchBudgetSeconds"] = "1",
                ["ExternalApis:Osrm:BaseUrl"] = "http://127.0.0.1:9/route/v1/foot/",
                ["ExternalApis:Osrm:TimeoutSeconds"] = "1",
                ["ExternalApis:Osrm:AllowPublicDemo"] = "false",
                ["Routing:DispatchJobsToWorker"] = "false",
                ["AiEnrichment:Provider"] = "local-rules",
                ["AiEnrichment:NebiusApiKey"] = string.Empty,
                ["AiEnrichment:OpenAiApiKey"] = string.Empty,
                ["Workers:OsmImport:Enabled"] = "false",
                ["Workers:Routing:Enabled"] = "false",
                ["Workers:TileWarming:Enabled"] = "false"
            });
        });
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(
        WebApplicationFactoryClientOptions? options = null,
        Action<HttpClient>? configureClient = null)
    {
        var client = options is null ? CreateClient() : CreateClient(options);
        configureClient?.Invoke(client);
        var registerRequest = new RegisterRequest(
            $"integration-{Guid.NewGuid():N}@example.com",
            "P@ssword123!",
            "Integration Test User");

        var response = await client.PostAsJsonAsync("/api/v1/auth/register", registerRequest, JsonOptions);
        response.EnsureSuccessStatusCode();

        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions)
            ?? throw new InvalidOperationException("Auth response did not contain a token.");

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Token);

        return client;
    }

    public async Task<HttpClient> CreateAdminAuthenticatedClientAsync(
        WebApplicationFactoryClientOptions? options = null,
        Action<HttpClient>? configureClient = null)
    {
        var client = await CreateAuthenticatedClientAsync(options, configureClient);
        var accessToken = client.DefaultRequestHeaders.Authorization?.Parameter
            ?? throw new InvalidOperationException("Authenticated client did not contain an access token.");
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(accessToken);
        var userId = jwt.Claims.FirstOrDefault(claim =>
                claim.Type == JwtRegisteredClaimNames.NameId
                || claim.Type == System.Security.Claims.ClaimTypes.NameIdentifier)
            ?.Value
            ?? throw new InvalidOperationException("Authenticated token did not contain a user id.");

        await AdminRoleLock.WaitAsync();
        try
        {
            using var scope = Services.CreateScope();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<AccessCityUser>>();

            if (!await roleManager.RoleExistsAsync("Admin"))
            {
                var roleResult = await roleManager.CreateAsync(new IdentityRole("Admin"));
                if (!roleResult.Succeeded && !await roleManager.RoleExistsAsync("Admin"))
                {
                    throw new InvalidOperationException(
                        $"Could not create test Admin role: {string.Join(", ", roleResult.Errors.Select(error => error.Description))}");
                }
            }

            var user = await userManager.FindByIdAsync(userId)
                ?? throw new InvalidOperationException("Test user was not found after registration.");
            if (!await userManager.IsInRoleAsync(user, "Admin"))
            {
                var result = await userManager.AddToRoleAsync(user, "Admin");
                if (!result.Succeeded)
                {
                    throw new InvalidOperationException(
                        $"Could not grant test Admin role: {string.Join(", ", result.Errors.Select(error => error.Description))}");
                }
            }
        }
        finally
        {
            AdminRoleLock.Release();
        }

        return client;
    }

    public async Task ImportOsmAsync(HttpClient client)
    {
        await _importLock.WaitAsync();
        try
        {
            if (_osmImported && await HasImportedFixtureRouteGraphAsync())
            {
                return;
            }

            using var adminClient = await CreateAdminAuthenticatedClientAsync();
            var response = await adminClient.PostAsync("/api/v1/admin/osm/import", content: null);
            response.EnsureSuccessStatusCode();
            _osmImported = true;
        }
        finally
        {
            _importLock.Release();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _importLock.Dispose();
        }

        base.Dispose(disposing);
    }

    private async Task<bool> HasImportedFixtureRouteGraphAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS (
                       SELECT 1
                       FROM route_nodes
                       WHERE ST_Intersects(
                           "Location",
                           ST_MakeEnvelope(-1.9004, 52.4762, -1.8794, 52.4962, 4326))
                   )
               AND EXISTS (
                       SELECT 1
                       FROM route_edges
                       WHERE ST_Intersects(
                           "Geometry",
                           ST_MakeEnvelope(-1.9004, 52.4762, -1.8794, 52.4962, 4326))
                   );
            """;

        try
        {
            return await command.ExecuteScalarAsync() is true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return false;
        }
    }

    private void ResetDatabaseState()
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = """
            DO $$
            DECLARE
                current_table text;
            BEGIN
                IF EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'AspNetUsers') THEN
                    FOREACH current_table IN ARRAY ARRAY[
                        'AspNetUserTokens',
                        'AspNetUserRoles',
                        'AspNetUserLogins',
                        'AspNetUserClaims',
                        'AspNetRoleClaims',
                        'AspNetRoles',
                        'refresh_token',
                        'refresh_tokens',
                        'hazard_report',
                        'hazard_reports',
                        'infrastructure_assets',
                        'route_edge_overlays',
                        'route_edges',
                        'route_nodes',
                        'processed_integration_messages',
                        'osm_import_jobs',
                        'feed_ingestion_runs',
                        'support_contact_submissions',
                        'AspNetUsers'
                    ]
                    LOOP
                        IF EXISTS (
                            SELECT 1
                            FROM information_schema.tables
                            WHERE table_schema = 'public'
                              AND table_name = current_table
                        ) THEN
                            EXECUTE format('TRUNCATE TABLE public.%I RESTART IDENTITY CASCADE', current_table);
                        END IF;
                    END LOOP;
                END IF;
            END $$;
            """;
        command.ExecuteNonQuery();
    }

    private static string ResolveHostTestConnectionString(IConfiguration configuration)
    {
        var connectionString = PostgresConnectionStringResolver.Resolve(configuration);
        var builder = new NpgsqlConnectionStringBuilder(connectionString);

        // appsettings.json is shared with Compose and therefore uses the
        // service DNS name `db`. WebApplicationFactory runs in the host
        // process, where that name does not exist; point only the test
        // process at the published Docker Desktop port. Both values remain
        // explicitly overridable for CI or a test runner inside Compose.
        var configuredHost = Environment.GetEnvironmentVariable("ACCESSCITY_TEST_POSTGRES_HOST");
        if (!string.IsNullOrWhiteSpace(configuredHost))
        {
            builder.Host = configuredHost;
        }
        else if (string.Equals(builder.Host, "db", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(builder.Host, "postgres", StringComparison.OrdinalIgnoreCase))
        {
            builder.Host = "127.0.0.1";
        }

        var configuredPort = Environment.GetEnvironmentVariable("ACCESSCITY_TEST_POSTGRES_PORT");
        if (int.TryParse(configuredPort, out var port) && port is > 0 and <= 65535)
        {
            builder.Port = port;
        }

        return builder.ConnectionString;
    }
}
