using System.Net;
using System.Text;
using System.Security.Claims;
using System.Threading.RateLimiting;
using AccessCity.API.Common;
using AccessCity.API.Configuration;
using AccessCity.API.Data;
using AccessCity.API.HealthChecks;
using AccessCity.API.Messaging;
using AccessCity.API.Messaging.Kafka;
using AccessCity.API.Models;
using AccessCity.API.Models.Identity;
using AccessCity.API.Modules;
using AccessCity.API.Security;
using AccessCity.API.Services;
using AccessCity.API.Services.Security;
using AccessCity.API.Serialization;
using AccessCity.API.Validators;
using FluentValidation;
using FluentValidation.AspNetCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using StackExchange.Redis;

namespace AccessCity.API.Extensions;

/// <summary>
/// Centralises all DI registrations for the AccessCity API.
/// Each public method maps to a logical slice of the system.
/// </summary>
public static class DependencyInjection
{
    private const string DevelopmentJwtKey =
        "AccessCity_Secret_Key_Secure_Long_Enough_For_HS512_2026_Development_Phase_64_Bytes_Long_!!!_STILL_ENFORCING_LENGTH_HE_HE";
    private const string DockerComposeDevelopmentJwtKey = "AccessCity_Secret_Key_For_Dev_2026_Placeholder";

    // ───────────────────────────── Messaging ─────────────────────────────

    public static IServiceCollection AddMessaging(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<KafkaOptions>(configuration.GetSection(KafkaOptions.SectionName));
        services.AddSingleton<IIntegrationMessageStore, EfIntegrationMessageStore>();

        bool useKafka = configuration.GetValue<bool>("Messaging:UseKafka");

        ValidateProductionKafkaConfiguration(configuration, useKafka);

        if (useKafka)
        {
            services.AddSingleton<KafkaMessageBus>();
            services.AddSingleton<IMessageBus>(sp => sp.GetRequiredService<KafkaMessageBus>());
            services.AddSingleton<IKafkaTopicInitializer>(sp => sp.GetRequiredService<KafkaMessageBus>());
            services.AddHostedService<KafkaTopicWarmupBackgroundService>();
        }
        else
        {
            services.AddSingleton<IMessageBus, InMemoryMessageBus>();
        }

        return services;
    }

    // ───────────────────────────── Database ──────────────────────────────

    public static IServiceCollection AddDatabase(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment env)
    {
        var postgresOptions = configuration.GetSection(PostgresOptions.SectionName).Get<PostgresOptions>() ?? new PostgresOptions();
        var resolvedConnectionString = PostgresConnectionStringResolver.Resolve(configuration, postgresOptions);
        if (!env.IsDevelopment() && PostgresConnectionStringResolver.IsDevelopmentPlaceholder(resolvedConnectionString))
        {
            throw new InvalidOperationException(
                "The development PostgreSQL connection string cannot be used outside Development. "
                + "Configure DATABASE_URL, DIRECT_DATABASE_URL, or Postgres:ConnectionString with a deployment secret.");
        }

        var dbContextPoolSize = Math.Max(1, postgresOptions.DbContextPoolSize);

        services.AddDbContextPool<AppDbContext>((serviceProvider, options) =>
        {
            var config = serviceProvider.GetRequiredService<IConfiguration>();
            var connectionString = PostgresConnectionStringResolver.Resolve(config);

            if (env.IsDevelopment()
                && string.IsNullOrEmpty(connectionString)
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("USE_POSTGRES")))
            {
                options.UseInMemoryDatabase("AccessCityMemoryDb");
                options.ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
            }
            else
            {
                ConfigureNpgsql(options, config);
            }
        }, dbContextPoolSize);

        // ── Bounded-context DbContexts (CQRS database decomposition) ──
        // Each uses a dedicated connection string if configured; otherwise
        // falls back to the shared DefaultConnection for single-database mode.

        services.AddDbContextPool<HazardDbContext>((serviceProvider, options) =>
        {
            var config = serviceProvider.GetRequiredService<IConfiguration>();
            var hazardConn = config.GetConnectionString("HazardDb");
            if (env.IsDevelopment()
                && string.IsNullOrEmpty(hazardConn)
                && string.IsNullOrEmpty(PostgresConnectionStringResolver.Resolve(config))
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("USE_POSTGRES")))
            {
                options.UseInMemoryDatabase("AccessCityMemoryDb");
                options.ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
            }
            else
            {
                ConfigureNpgsqlForContext<HazardDbContext>(options, config, hazardConn);
            }
        }, Math.Max(1, dbContextPoolSize / 2));

        services.AddDbContextPool<RoutingDbContext>((serviceProvider, options) =>
        {
            var config = serviceProvider.GetRequiredService<IConfiguration>();
            var routingConn = config.GetConnectionString("RoutingDb");
            if (env.IsDevelopment()
                && string.IsNullOrEmpty(routingConn)
                && string.IsNullOrEmpty(PostgresConnectionStringResolver.Resolve(config))
                && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("USE_POSTGRES")))
            {
                options.UseInMemoryDatabase("AccessCityMemoryDb");
                options.ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
            }
            else
            {
                ConfigureNpgsqlForContext<RoutingDbContext>(options, config, routingConn);
            }
        }, Math.Max(1, dbContextPoolSize / 2));

        services.AddScoped<IHotPathDbContextFactory, HotPathDbContextFactory>();

        return services;
    }

    private static void ConfigureNpgsql(DbContextOptionsBuilder options, IConfiguration configuration)
    {
        var postgresOptions = configuration.GetSection(PostgresOptions.SectionName).Get<PostgresOptions>() ?? new PostgresOptions();
        var connectionString = PostgresConnectionStringResolver.Resolve(configuration, postgresOptions);
        var schema = PostgresConnectionStringResolver.GetPrimarySearchPath(connectionString);

        options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));

        options.UseNpgsql(connectionString, npgsql =>
        {
            npgsql.UseNetTopologySuite();
            npgsql.MapEnum<DatabaseHazardStatus>("hazard_status");
            npgsql.CommandTimeout(Math.Max(1, postgresOptions.CommandTimeoutSeconds));
            if (!string.IsNullOrWhiteSpace(schema))
            {
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema);
            }
        });
    }

    /// <summary>
    /// Configures a bounded-context DbContext with an optional dedicated connection string.
    /// Falls back to the shared DefaultConnection when the dedicated string is not configured.
    /// </summary>
    private static void ConfigureNpgsqlForContext<TContext>(
        DbContextOptionsBuilder options,
        IConfiguration configuration,
        string? dedicatedConnectionString) where TContext : DbContext
    {
        var postgresOptions = configuration.GetSection(PostgresOptions.SectionName).Get<PostgresOptions>() ?? new PostgresOptions();
        var connectionString = !string.IsNullOrWhiteSpace(dedicatedConnectionString)
            ? dedicatedConnectionString
            : PostgresConnectionStringResolver.Resolve(configuration, postgresOptions);
        var schema = PostgresConnectionStringResolver.GetPrimarySearchPath(connectionString);

        options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));

        options.UseNpgsql(connectionString, npgsql =>
        {
            npgsql.UseNetTopologySuite();
            npgsql.MapEnum<DatabaseHazardStatus>("hazard_status");
            npgsql.CommandTimeout(Math.Max(1, postgresOptions.CommandTimeoutSeconds));
            if (!string.IsNullOrWhiteSpace(schema))
            {
                npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema);
            }
        });
    }

    // ───────────────────────────── Infrastructure ────────────────────────

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ValidateProductionDistributedCacheConfiguration(configuration);

        services.Configure<PostgresOptions>(configuration.GetSection(PostgresOptions.SectionName));
        services.AddSingleton<AccessCityMetrics>();

        var redisConnection = configuration.GetConnectionString("Redis")
            ?? configuration["REDIS_CONNECTION"];
        if (!string.IsNullOrWhiteSpace(redisConnection))
        {
            services.AddSingleton<IConnectionMultiplexer>(_ =>
            {
                var options = ConfigurationOptions.Parse(redisConnection);
                options.AbortOnConnectFail = false;
                return ConnectionMultiplexer.Connect(options);
            });
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redisConnection;
            });
        }
        else
        {
            // Docker / local dev without Redis: HybridCache L2 uses in-process IDistributedCache.
            services.AddDistributedMemoryCache();
        }

        services.AddHttpClient();
        services.AddMemoryCache();

#pragma warning disable EXTEXP0018
        services.AddHybridCache(options =>
        {
            options.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                Expiration = TimeSpan.FromHours(1)
            };
        });
#pragma warning restore EXTEXP0018

        return services;
    }

    private static void ValidateProductionDistributedCacheConfiguration(IConfiguration configuration)
    {
        if (!IsProduction(configuration))
        {
            return;
        }

        var redisConnection = configuration.GetConnectionString("Redis")
            ?? configuration["REDIS_CONNECTION"];
        if (string.IsNullOrWhiteSpace(redisConnection))
        {
            throw new InvalidOperationException(
                "Production requires ConnectionStrings:Redis (or REDIS_CONNECTION). "
                + "An in-process distributed-cache fallback is not safe for multi-instance job/status recovery.");
        }
    }

    private static void ValidateProductionKafkaConfiguration(IConfiguration configuration, bool useKafka)
    {
        if (!useKafka || !IsProduction(configuration))
        {
            return;
        }

        var bootstrapServers = configuration["Kafka:BootstrapServers"];
        if (string.IsNullOrWhiteSpace(bootstrapServers)
            || bootstrapServers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Any(server => server.StartsWith("localhost:", StringComparison.OrdinalIgnoreCase)
                    || server.StartsWith("127.0.0.1:", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "Production Kafka requires an explicit non-loopback Kafka:BootstrapServers value.");
        }
    }

    private static bool IsProduction(IConfiguration configuration) =>
        string.Equals(
            configuration["ASPNETCORE_ENVIRONMENT"] ?? configuration["DOTNET_ENVIRONMENT"],
            Environments.Production,
            StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── Application Services ──────────────────

    public static IServiceCollection AddApplicationServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? hostEnvironment = null)
    {
        services.Configure<HotPathWarmupOptions>(configuration.GetSection(HotPathWarmupOptions.SectionName));

        services
            .AddExternalApisModule(configuration, hostEnvironment)
            .AddHazardsModule(configuration)
            .AddRiskModule()
            .AddRoutingModule(configuration)
            .AddMapsModule(configuration)
            .AddOsmImportModule(configuration);

        services.AddScoped<IAccountService, AccountService>();
        services.AddHostedService<AccessCity.API.Services.Background.HotPathWarmupBackgroundService>();

        // API Versioning
        services.AddApiVersioning(options =>
        {
            options.DefaultApiVersion = new Asp.Versioning.ApiVersion(1, 0);
            options.AssumeDefaultVersionWhenUnspecified = true;
            options.ReportApiVersions = true;
            options.ApiVersionReader = new Asp.Versioning.UrlSegmentApiVersionReader();
        }).AddApiExplorer(options =>
        {
            options.GroupNameFormat = "'v'VVV";
            options.SubstituteApiVersionInUrl = true;
        });

        return services;
    }

    // ───────────────────────────── Security ──────────────────────────────

    public static IServiceCollection AddSecurity(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment env)
    {
        // Identity
        services.AddIdentityCore<AccessCityUser>(options =>
        {
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredLength = 6;
            options.User.RequireUniqueEmail = true;
        })
        .AddRoles<IdentityRole>()
        .AddEntityFrameworkStores<AppDbContext>()
        .AddDefaultTokenProviders();

        services.AddScoped<IPasswordHasher<AccessCityUser>, Argon2PasswordHasher<AccessCityUser>>();
        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IRefreshTokenRevocationService, RefreshTokenRevocationService>();

        // JWT
        ValidateProductionJwtConfiguration(configuration, env);
        var jwtKeys = ResolveJwtSigningKeys(configuration, env);

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        if (context.Request.Cookies.TryGetValue(
                                WebSessionCookies.AccessToken,
                                out var accessToken)
                            && !string.IsNullOrWhiteSpace(accessToken))
                        {
                            context.Token = accessToken;
                        }

                        return Task.CompletedTask;
                    }
                };
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = jwtKeys[0],
                    IssuerSigningKeyResolver = (_, _, _, _) => jwtKeys,
                    ValidateIssuer = true,
                    ValidIssuer = configuration["Jwt:Issuer"] ?? "AccessCity.API",
                    ValidateAudience = true,
                    ValidAudience = configuration["Jwt:Audience"] ?? "AccessCity.App",
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero
                };
            });

        services.AddAuthorization(options =>
        {
            options.AddPolicy(
                AccessCityAuthorizationPolicies.AdminOnly,
                policy => policy.RequireAuthenticatedUser()
                    .AddRequirements(new AdminOnlyRequirement()));
        });
        services.AddScoped<IAuthorizationHandler, AdminOnlyAuthorizationHandler>();

        services.Configure<AccessCityRateLimitingOptions>(
            configuration.GetSection(AccessCityRateLimitingOptions.SectionName));

        // Rate limiting. Global limits are intentionally broad; named endpoint
        // policies shed expensive traffic before it can consume DB, Kafka, or route-worker capacity.
        var rateLimitOptions = configuration
            .GetSection(AccessCityRateLimitingOptions.SectionName)
            .Get<AccessCityRateLimitingOptions>() ?? new AccessCityRateLimitingOptions();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (context, cancellationToken) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    context.HttpContext.Response.Headers.RetryAfter =
                        Math.Ceiling(retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                var endpoint = context.HttpContext.GetEndpoint();
                var policyName = endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
                    ?? "global";

                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (!context.HttpContext.Response.HasStarted)
                {
                    await context.HttpContext.Response.WriteAsJsonAsync(
                        new ApiError(
                            "Too many requests.",
                            CorrelationId: context.HttpContext.TraceIdentifier,
                            Detail: $"The {policyName} traffic budget is exhausted. Retry after backoff or use the async job endpoint for route computation."),
                        cancellationToken);
                }
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: ResolveRateLimitPartitionKey(context),
                    factory: _ => BuildSlidingWindowOptions(rateLimitOptions.Global)));

            // Controllers carry endpoint metadata for documentation and future hosting
            // adapters. The configured class budgets are enforced by the single
            // path-aware TrafficBackpressureMiddleware; keeping these named policies
            // as no-ops avoids charging each request twice.
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.Auth);
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.RoutingHeavy);
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.RoutingPoll);
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.HotRead);
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.Tile);
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.Write);
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.Upload);
            AddNoOpEndpointPolicy(options, AccessCityRateLimitPolicies.AiAssist);
        });

        return services;
    }

    private static SlidingWindowRateLimiterOptions BuildSlidingWindowOptions(RateLimitWindowOptions rule) =>
        new()
        {
            PermitLimit = Math.Max(1, rule.PermitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, rule.WindowSeconds)),
            SegmentsPerWindow = Math.Clamp(rule.SegmentsPerWindow, 1, Math.Max(1, rule.WindowSeconds)),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = Math.Max(0, rule.QueueLimit)
        };

    private static void AddNoOpEndpointPolicy(RateLimiterOptions options, string policyName)
    {
        options.AddPolicy(policyName, context =>
            RateLimitPartition.GetNoLimiter(ResolveRateLimitPartitionKey(context)));
    }

    private static string ResolveRateLimitPartitionKey(HttpContext context)
    {
        var subject = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub")
            ?? context.User.Identity?.Name;
        if (!string.IsNullOrWhiteSpace(subject))
        {
            return "user:" + subject;
        }

        return "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");
    }

    private static IReadOnlyList<SecurityKey> ResolveJwtSigningKeys(IConfiguration configuration, IWebHostEnvironment env)
    {
        var currentKey = configuration["Jwt:Key"];
        if (string.IsNullOrWhiteSpace(currentKey))
        {
            if (!env.IsDevelopment())
            {
                throw new InvalidOperationException("Jwt:Key must be configured outside Development.");
            }

            currentKey = DevelopmentJwtKey;
        }

        if (!env.IsDevelopment() &&
            (string.Equals(currentKey, DevelopmentJwtKey, StringComparison.Ordinal) ||
             string.Equals(currentKey, DockerComposeDevelopmentJwtKey, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("The development JWT signing key cannot be used outside Development.");
        }

        var keys = new List<string> { currentKey };
        var previousKeys = configuration["Jwt:PreviousKeys"];
        if (!string.IsNullOrWhiteSpace(previousKeys))
        {
            keys.AddRange(previousKeys.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return keys
            .Distinct(StringComparer.Ordinal)
            .Select(key => new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)))
            .Cast<SecurityKey>()
            .ToList();
    }

    private static void ValidateProductionJwtConfiguration(IConfiguration configuration, IWebHostEnvironment env)
    {
        if (env.IsDevelopment())
        {
            return;
        }

        var configuredKeys = new[]
            {
                configuration["Jwt:Key"],
                configuration["Jwt:PreviousKeys"]
            }
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .SelectMany(value => value!.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        var weakKey = configuredKeys.FirstOrDefault(key => Encoding.UTF8.GetByteCount(key) < 32);
        if (weakKey is not null)
        {
            throw new InvalidOperationException(
                "Production JWT signing keys must contain at least 32 UTF-8 bytes. "
                + "Use a secret-managed, randomly generated key and rotate it through Jwt:PreviousKeys.");
        }
    }

    // ───────────────────────────── Observability ─────────────────────────

    public static IServiceCollection AddObservability(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOpenTelemetry()
            .ConfigureResource(rb => rb.AddService("AccessCity.API"))
            .WithTracing(tracing => tracing
                .AddSource("AccessCity.API")
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddEntityFrameworkCoreInstrumentation()
                .AddOtlpExporter())
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(AccessCityMetrics.MeterName)
                .AddMeter("Microsoft.EntityFrameworkCore")
                .AddOtlpExporter());

        services.AddHealthChecks()
            .AddCheck<PostgresHealthCheck>("db", tags: new[] { "ready" })
            .AddCheck<DistributedCacheHealthCheck>("cache", tags: new[] { "ready" })
            .AddCheck<KafkaHealthCheck>("kafka", tags: new[] { "ready" })
            .AddCheck<RouteGraphCoverageHealthCheck>(
                "route_graph",
                failureStatus: configuration.GetValue<bool>("Routing:RequireRouteGraphForReadiness")
                    ? HealthStatus.Unhealthy
                    : HealthStatus.Degraded,
                tags: new[] { "ready" })
            .AddCheck<RouteGraphArtifactManifestHealthCheck>(
                "route_graph_artifacts",
                failureStatus: configuration.GetValue<bool>("Routing:RequireRouteGraphForReadiness")
                    ? HealthStatus.Unhealthy
                    : HealthStatus.Degraded,
                tags: new[] { "ready" });
        services.AddSingleton<CachedReadinessService>();
        services.AddHostedService<ReadinessWarmupBackgroundService>();

        return services;
    }

    // ───────────────────────────── Web / MVC ─────────────────────────────

    public static IServiceCollection AddWebServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment env)
    {
        ValidateProductionWebConfiguration(configuration, env);

        var requestProtection = configuration
            .GetSection(AccessCityRequestProtectionOptions.SectionName)
            .Get<AccessCityRequestProtectionOptions>() ?? new AccessCityRequestProtectionOptions();

        services.Configure<AccessCityRequestProtectionOptions>(
            configuration.GetSection(AccessCityRequestProtectionOptions.SectionName));

        services.Configure<KestrelServerOptions>(options =>
        {
            options.Limits.MaxRequestBodySize = Math.Max(1024 * 1024, requestProtection.MaxRequestBodyBytes);
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(
                Math.Clamp(requestProtection.RequestHeadersTimeoutSeconds, 1, 120));
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(
                Math.Clamp(requestProtection.KeepAliveTimeoutSeconds, 5, 300));

            if (requestProtection.MaxConcurrentConnections is > 0)
            {
                options.Limits.MaxConcurrentConnections = requestProtection.MaxConcurrentConnections;
            }
        });

        services.Configure<FormOptions>(options =>
        {
            options.MultipartBodyLengthLimit = Math.Max(1024 * 1024, requestProtection.MaxRequestBodyBytes);
        });

        services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = BuildRequestTimeoutPolicy(requestProtection.DefaultTimeoutSeconds);
            options.AddPolicy(
                AccessCityRequestTimeoutPolicies.ShortRead,
                BuildRequestTimeoutPolicy(requestProtection.ShortReadTimeoutSeconds));
            options.AddPolicy(
                AccessCityRequestTimeoutPolicies.RouteSync,
                BuildRequestTimeoutPolicy(requestProtection.RouteSyncTimeoutSeconds));
            options.AddPolicy(
                AccessCityRequestTimeoutPolicies.RouteAsyncSubmit,
                BuildRequestTimeoutPolicy(requestProtection.RouteAsyncSubmitTimeoutSeconds));
            options.AddPolicy(
                AccessCityRequestTimeoutPolicies.AiAssist,
                BuildRequestTimeoutPolicy(requestProtection.AiAssistTimeoutSeconds));
            options.AddPolicy(
                AccessCityRequestTimeoutPolicies.Upload,
                BuildRequestTimeoutPolicy(requestProtection.UploadTimeoutSeconds));
        });

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            foreach (var value in configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? Array.Empty<string>())
            {
                if (IPAddress.TryParse(value, out var address))
                {
                    options.KnownProxies.Add(address);
                }
            }

            foreach (var value in configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? Array.Empty<string>())
            {
                if (Microsoft.AspNetCore.HttpOverrides.IPNetwork.TryParse(value, out var network)
                    && network is not null)
                {
                    options.KnownNetworks.Add(network);
                }
            }
        });

        services.AddControllers(options =>
        {
            options.Filters.Add<Filters.OverpassExceptionFilter>();
            options.Filters.Add<Filters.BadRequestExceptionFilter>();
            options.Filters.Add<Filters.RouteJobPersistenceExceptionFilter>();
        })
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new CoordinateJsonConverter());
            var factory = new NetTopologySuite.IO.Converters.GeoJsonConverterFactory();
            options.JsonSerializerOptions.Converters.Add(factory);
            options.JsonSerializerOptions.NumberHandling =
                System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals;
        });

        services.AddFluentValidationAutoValidation();
        services.AddValidatorsFromAssemblyContaining<CreateHazardRequestValidator>();

        services.AddOpenApi();
        services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
            {
                var allowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
                if (env.IsDevelopment() && allowedOrigins.Length == 0)
                {
                    policy.WithOrigins(
                            "http://localhost:19006",
                            "http://localhost:19007",
                            "http://localhost:8081",
                            "http://127.0.0.1:19006",
                            "http://127.0.0.1:19007",
                            "http://127.0.0.1:8081")
                        .AllowAnyMethod()
                        .AllowAnyHeader()
                        .AllowCredentials();
                    return;
                }

                policy.WithOrigins(allowedOrigins)
                    .AllowAnyMethod()
                    .AllowAnyHeader()
                    .AllowCredentials();
            });
        });

        services.AddSignalR();

        return services;
    }

    private static void ValidateProductionWebConfiguration(IConfiguration configuration, IWebHostEnvironment env)
    {
        if (env.IsDevelopment())
        {
            return;
        }

        var allowedHosts = (configuration["AllowedHosts"] ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allowedHosts.Length == 0 || allowedHosts.Any(host => host == "*"))
        {
            throw new InvalidOperationException(
                "AllowedHosts must contain explicit production hostnames; wildcard hosts are not allowed outside Development.");
        }

        var allowedOrigins = configuration
            .GetSection("Cors:AllowedOrigins")
            .Get<string[]>() ?? Array.Empty<string>();
        if (allowedOrigins.Length == 0 || allowedOrigins.Any(origin => string.Equals(origin, "*", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                "Cors:AllowedOrigins must contain at least one explicit browser origin outside Development.");
        }
    }

    private static RequestTimeoutPolicy BuildRequestTimeoutPolicy(int timeoutSeconds) =>
        new()
        {
            Timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds)),
            TimeoutStatusCode = StatusCodes.Status503ServiceUnavailable,
            WriteTimeoutResponse = async context =>
            {
                if (!context.Response.HasStarted)
                {
                    await context.Response.WriteAsJsonAsync(
                        new ApiError(
                            "Request timed out.",
                            CorrelationId: context.TraceIdentifier,
                            Detail: "The request exceeded the production latency budget. Retry with backoff or use the async route job endpoint for heavy route computation."),
                        context.RequestAborted);
                }
            }
        };
}
