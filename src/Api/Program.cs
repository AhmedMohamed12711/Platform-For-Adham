using System.Diagnostics;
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
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.OpenApi.Models;
using Serilog;
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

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
        .WriteTo.Console()
        .WriteTo.File(Path.Combine(logsPath, "api-.log"), rollingInterval: RollingInterval.Day));

    builder.Services.AddControllers();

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
        .AddCheck<DatabaseHealthCheck>("database");

    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.AddFixedWindowLimiter("OtpLimiter", opt =>
        {
            opt.Window = TimeSpan.FromMinutes(1);
            opt.PermitLimit = 3;
            opt.QueueLimit = 0;
        });
        // Protect auth endpoints from brute-force attacks
        options.AddFixedWindowLimiter("AuthLimiter", opt =>
        {
            opt.Window = TimeSpan.FromMinutes(1);
            opt.PermitLimit = 10;
            opt.QueueLimit = 0;
        });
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

    await Infrastructure.DependencyInjection.SeedDatabaseAsync(app.Services);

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

    app.UseMiddleware<ExceptionHandlingMiddleware>();

    app.UseSerilogRequestLogging(options =>
    {
        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("TraceId", Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier);
            diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value);
            diagnosticContext.Set("RequestScheme", httpContext.Request.Scheme);
        };
    });

    // Swagger only in Development — never expose API docs in Production
    if (app.Environment.IsDevelopment())
    {
        app.UseSwagger();
        app.UseSwaggerUI(c =>
        {
            c.SwaggerEndpoint("/swagger/v1/swagger.json", "3D Learning Platform API v1");
            c.RoutePrefix = "swagger";
        });
    }

    app.UseHttpsRedirection();
    app.UseStaticFiles();

    app.UseCors("ConfiguredCors");
    app.UseRateLimiter();

    app.UseAuthentication();
    app.UseAuthorization();

    app.UseHangfireDashboard("/hangfire", new DashboardOptions
    {
        Authorization = [new AdminOnlyHangfireAuthorizationFilter()]
    });

    app.MapGet("/", () => Results.Ok(new
    {
        service = "3D Learning Platform API",
        status = "running",
        health = "/health"
    }));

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
