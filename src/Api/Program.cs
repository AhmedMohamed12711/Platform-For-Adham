using System.Diagnostics;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Api.Health;
using Api.Middleware;
using Api.Security;
using Api.Services;
using Application;
using Application.Common.Interfaces;
using Hangfire;
using Hangfire.SqlServer;
using Infrastructure;
using Infrastructure.BackgroundJobs;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi.Models;
using Serilog;
using Serilog.Events;

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .CreateBootstrapLogger();

AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
{
    if (eventArgs.ExceptionObject is Exception ex)
    {
        Log.Fatal(ex, "Unhandled AppDomain exception (IsTerminating={IsTerminating})", eventArgs.IsTerminating);
    }
};

TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
{
    Log.Error(eventArgs.Exception, "Unobserved task exception");
    eventArgs.SetObserved();
};

try
{
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
    {
        Args = args,
        ContentRootPath = AppContext.BaseDirectory
    });

    var logsPath = Path.Combine(AppContext.BaseDirectory, "logs");
    if (!Directory.Exists(logsPath))
    {
        Directory.CreateDirectory(logsPath);
    }

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Application", "ThreeDPlatform.Api")
        .Enrich.WithProperty("Environment", context.HostingEnvironment.EnvironmentName)
        .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj} {Properties:j}{NewLine}{Exception}")
        .WriteTo.File(
            Path.Combine(logsPath, "api-.log"),
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 30,
            fileSizeLimitBytes: 50_000_000,
            rollOnFileSizeLimit: true,
            shared: true,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{SourceContext}] {Message:lj} {Properties:j}{NewLine}{Exception}")
        .WriteTo.File(
            Path.Combine(logsPath, "errors-.log"),
            restrictedToMinimumLevel: LogEventLevel.Warning,
            rollingInterval: RollingInterval.Day,
            retainedFileCountLimit: 60,
            fileSizeLimitBytes: 50_000_000,
            rollOnFileSizeLimit: true,
            shared: true,
            outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{SourceContext}] {Message:lj} {Properties:j}{NewLine}{Exception}"));

    builder.Services.AddControllers();
    builder.Services.Configure<FormOptions>(o =>
    {
        o.MultipartBodyLengthLimit = 524_288_000; // 500 MB, keep in sync with UploadsController
        o.ValueLengthLimit = int.MaxValue;
    });
    builder.Services.AddResponseCompression(options =>
    {
        options.EnableForHttps = true;
    });

    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddSwaggerGen(options =>
    {
        options.SwaggerDoc("v1", new OpenApiInfo
        {
            Title = "3D Learning Platform API",
            Version = "v1",
            Description = "API for 3D & Architecture Visualization Online Learning Platform"
        });

        options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
        {
            Name = "Authorization",
            Type = SecuritySchemeType.Http,
            Scheme = "Bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description = "Enter JWT token in format: Bearer {your token}"
        });

        options.AddSecurityRequirement(new OpenApiSecurityRequirement
        {
            {
                new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "Bearer"
                    }
                },
                Array.Empty<string>()
            }
        });
    });

    builder.Services.AddHttpContextAccessor();
    builder.Services.AddScoped<ICurrentUserService, CurrentUserService>();

    builder.Services.AddApplicationServices();
    builder.Services.AddInfrastructureServices(builder.Configuration, builder.Environment);

    var jwtSecret = builder.Configuration["JwtSettings:Secret"];
    if (string.IsNullOrWhiteSpace(jwtSecret) || jwtSecret == "__JWT_SECRET__" || jwtSecret.Length < 32)
    {
        throw new InvalidOperationException(
            "FATAL: JwtSettings:Secret is not configured or invalid (must be at least 32 characters and not a placeholder). Set it via environment variables, user-secrets, or GitHub Secrets. Never commit production secrets to source control.");
    }

    var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required.");
    }

    builder.Services.AddHangfire(config => config
        .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
        .UseSimpleAssemblyNameTypeSerializer()
        .UseRecommendedSerializerSettings()
        .UseSqlServerStorage(connectionString, new SqlServerStorageOptions
        {
            PrepareSchemaIfNecessary = true,
            SlidingInvisibilityTimeout = TimeSpan.FromMinutes(5),
            QueuePollInterval = TimeSpan.FromSeconds(15)
        }));
    builder.Services.AddHangfireServer();

    builder.Services.AddHealthChecks()
        .AddCheck<LivenessHealthCheck>("liveness", tags: ["live"])
        .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"])
        .AddCheck<StorageHealthCheck>("storage", tags: ["ready"]);

    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        // Per-IP OTP limiter — 3 OTPs per minute per IP
        options.AddPolicy("OtpLimiter", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 3,
                    QueueLimit = 0
                }));

        // Per-IP Auth limiter — 10 attempts per minute per IP
        options.AddPolicy("AuthLimiter", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 10,
                    QueueLimit = 0
                }));

        // Per-IP Checkout limiter — 5 checkout attempts per minute per IP
        options.AddPolicy("CheckoutLimiter", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 5,
                    QueueLimit = 0
                }));

        // Per-IP Upload limiter — 10 uploads per minute per IP
        options.AddPolicy("UploadLimiter", httpContext =>
            RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    Window = TimeSpan.FromMinutes(1),
                    PermitLimit = 10,
                    QueueLimit = 0
                }));
    });

    builder.Services.AddCors(options =>
    {
        options.AddPolicy("ConfiguredCors", policy =>
        {
            var allowedOrigins = builder.Configuration
                .GetSection("Cors:AllowedOrigins")
                .Get<string[]>() ?? [];

            var cleanOrigins = allowedOrigins
                .Where(o => !string.IsNullOrWhiteSpace(o) && o != "*")
                .ToArray();

            if (cleanOrigins.Length > 0)
            {
                policy.WithOrigins(cleanOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            }
            else if (builder.Environment.IsDevelopment())
            {
                // Development: allow localhost origins only — still no wildcard with credentials
                policy.WithOrigins("http://localhost:3000", "http://localhost:5173", "http://localhost:4200", "https://localhost:7001")
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            }
            else
            {
                // Production with no origins configured: deny all cross-origin requests
                policy.WithOrigins("https://platformofcourses.runasp.net")
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials();
            }
        });
    });

    var app = builder.Build();

    if (args.Contains("--migrate", StringComparer.OrdinalIgnoreCase))
    {
        await Infrastructure.DependencyInjection.ApplyMigrationsAsync(app.Services);
        return;
    }

    var applyMigrationsOnStartup = builder.Configuration.GetValue<bool?>("Database:ApplyMigrationsOnStartup")
        ?? app.Environment.IsDevelopment();
    var seedOnStartup = builder.Configuration.GetValue<bool?>("Database:SeedOnStartup")
        ?? true;

    await Infrastructure.DependencyInjection.SeedDatabaseAsync(
        app.Services,
        builder.Configuration,
        app.Environment,
        applyMigrations: applyMigrationsOnStartup,
        seedReferenceData: seedOnStartup);

    if (!app.Environment.IsDevelopment())
    {
        var storageBasePath = Infrastructure.Storage.StoragePaths.ResolveBasePath(builder.Configuration);
        var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
        Infrastructure.Storage.StoragePaths.EnsureWritable(storageBasePath, startupLogger);

        var payPalWebhookId = builder.Configuration["PayPalSettings:WebhookId"];
        if (string.IsNullOrWhiteSpace(payPalWebhookId))
        {
            Log.Warning("PayPalSettings:WebhookId is not configured in {Environment}. PayPal webhooks will reject requests until configured.", app.Environment.EnvironmentName);
        }
    }

    var recurringJobs = app.Services.GetRequiredService<IRecurringJobManager>();
    recurringJobs.AddOrUpdate<CertificateIssuingJob>(
        "certificate-issuing",
        job => job.IssueEligibleCertificatesAsync(),
        Cron.Hourly);

    // Order expiry is now handled by its own dedicated job (not CertificateIssuingJob)
    recurringJobs.AddOrUpdate<OrderExpiryJob>(
        "pending-order-expiry",
        job => job.CancelExpiredPendingOrdersAsync(),
        "*/5 * * * *");

    // Reconciliation: capture PayPal orders where the approval callback was missed
    recurringJobs.AddOrUpdate<OrderReconciliationJob>(
        "paypal-order-reconciliation",
        job => job.ReconcilePendingPayPalOrdersAsync(),
        "*/15 * * * *");

    app.UseMiddleware<ExceptionHandlingMiddleware>();

    // Forward X-Forwarded-For / X-Forwarded-Proto from IIS reverse proxy
    // so that RemoteIpAddress in rate limiting reflects the real client IP.
    app.UseForwardedHeaders(new ForwardedHeadersOptions
    {
        ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor
                         | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto
    });

    // Security headers for production hardening
    app.Use(async (context, next) =>
    {
        context.Response.Headers.TryAdd("X-Content-Type-Options", "nosniff");
        context.Response.Headers.TryAdd("X-Frame-Options", "DENY");
        context.Response.Headers.TryAdd("Referrer-Policy", "strict-origin-when-cross-origin");
        context.Response.Headers.TryAdd("X-Permitted-Cross-Domain-Policies", "none");

        var path = context.Request.Path;
        if (!path.StartsWithSegments("/swagger") && !path.StartsWithSegments("/hangfire"))
        {
            context.Response.Headers.TryAdd("Content-Security-Policy", "default-src 'none'; frame-ancestors 'none'");
        }

        await next();
    });

    app.UseResponseCompression();

    app.UseSerilogRequestLogging(options =>
    {
        options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms (UserId={UserId}, TraceId={TraceId})";
        options.GetLevel = (httpContext, _, ex) =>
        {
            if (ex != null || httpContext.Response.StatusCode >= 500)
                return LogEventLevel.Error;
            if (httpContext.Response.StatusCode >= 400)
                return LogEventLevel.Warning;
            if (httpContext.Request.Path.StartsWithSegments("/health"))
                return LogEventLevel.Verbose;
            return LogEventLevel.Information;
        };
        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("TraceId", Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier);
            diagnosticContext.Set("UserId", httpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous");
            diagnosticContext.Set("ClientIp", httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown");
            diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
            diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
        };
    });

    // Swagger UI: enabled in Development or when explicitly enabled via Swagger:Enabled
    if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Swagger:Enabled"))
    {
        app.UseSwagger();
        app.UseSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "3D Learning Platform API v1");
            c.RoutePrefix = "swagger";
        });
    }

    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    app.UseHttpsRedirection();
    app.UseStaticFiles();

    app.UseCors("ConfiguredCors");
    app.UseRateLimiter();

    app.UseAuthentication();
    app.UseAuthorization();

    // Hangfire Dashboard: enabled in Development or when explicitly enabled via Hangfire:DashboardEnabled
    if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Hangfire:DashboardEnabled"))
    {
        app.UseHangfireDashboard("/hangfire", new DashboardOptions
        {
            Authorization = [new AdminOnlyHangfireAuthorizationFilter()]
        });
    }

    app.MapGet("/", () => Results.Ok(new
    {
        service = "3D Learning Platform API",
        status = "running",
        health_live = "/health/live",
        health_ready = "/health/ready"
    }));

    // /health/live — always 200 if process is running (liveness probe)
    app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("live")
    });

    // /health/ready — checks DB + storage (readiness probe)
    app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready")
    });

    // /health — legacy full check (all)
    app.MapHealthChecks("/health");
    app.MapControllers();

    app.Run();
}
catch (Exception ex) when (ex.GetType().Name == "HostAbortedException")
{
    throw;
}
catch (Exception ex)
{
    Log.Fatal(ex, "API host terminated unexpectedly.");
    throw;
}
finally
{
    Log.CloseAndFlush();
}

public partial class Program { }
