using System.Text;
using Application.Common.Interfaces;
using Domain.Catalog;
using Domain.Identity;
using Domain.Learning;
using Domain.Payments;
using Infrastructure.BackgroundJobs;
using Infrastructure.Identity;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructureServices(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment? environment = null)
    {
        // Bind JwtSettings
        var jwtSettingsSection = configuration.GetSection(JwtSettings.SectionName);
        services.Configure<JwtSettings>(jwtSettingsSection);
        var jwtSettings = jwtSettingsSection.Get<JwtSettings>() ?? new JwtSettings();

        // Register EF Core DbContexts
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrEmpty(connectionString))
        {
            throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required.");
        }

        services.AddDbContext<IdentityDbContext>(options =>
            options.UseSqlServer(connectionString, b => b.MigrationsAssembly(typeof(IdentityDbContext).Assembly.FullName)));

        services.AddDbContext<CatalogDbContext>(options =>
            options.UseSqlServer(connectionString, b => b.MigrationsAssembly(typeof(CatalogDbContext).Assembly.FullName)));

        services.AddDbContext<PaymentsDbContext>(options =>
            options.UseSqlServer(connectionString, b => b.MigrationsAssembly(typeof(PaymentsDbContext).Assembly.FullName)));

        services.AddDbContext<LearningDbContext>(options =>
            options.UseSqlServer(connectionString, b => b.MigrationsAssembly(typeof(LearningDbContext).Assembly.FullName)));

        services.AddScoped<IIdentityDbContext>(provider => provider.GetRequiredService<IdentityDbContext>());
        services.AddScoped<ICatalogDbContext>(provider => provider.GetRequiredService<CatalogDbContext>());
        services.AddScoped<IPaymentsDbContext>(provider => provider.GetRequiredService<PaymentsDbContext>());
        services.AddScoped<ILearningDbContext>(provider => provider.GetRequiredService<LearningDbContext>());
        services.AddScoped<ILearningProgressDbContext>(provider => provider.GetRequiredService<LearningDbContext>());

        // Storage — MockFileStorage in Development only, LocalDiskFileStorage in Production
        if (environment?.IsDevelopment() == true)
        {
            services.AddSingleton<IFileStorage, Infrastructure.Storage.MockFileStorage>();
        }
        else
        {
            // Production: LocalDiskFileStorage — files in App_Data/storage (not publicly accessible)
            services.AddSingleton<IFileStorage, Infrastructure.Storage.LocalDiskFileStorage>();
        }
        services.AddScoped<IDownloadTokenCache, Infrastructure.Storage.DbDownloadTokenCache>();

        // Payment gateway: MockPaymentGateway only in Development.
        // Other environments get a fail-closed gateway until a real adapter is wired.
        if (environment?.IsDevelopment() == true)
        {
            services.AddScoped<IPaymentGateway, Infrastructure.Payments.MockPaymentGateway>();
        }
        else
        {
            services.AddScoped<IPaymentGateway, Infrastructure.Payments.RejectAllPaymentGateway>();
        }

        // ASP.NET Core Identity setup
        services.AddSingleton<ILookupNormalizer, UpperInvariantLookupNormalizer>();

        services
            .AddIdentityCore<User>(options =>
            {
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredLength = 8;
                options.User.RequireUniqueEmail = true;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddRoleManager<RoleManager<IdentityRole<Guid>>>()
            .AddEntityFrameworkStores<IdentityDbContext>();

        // Bind EmailSettings
        services.Configure<Infrastructure.Email.EmailSettings>(configuration.GetSection(Infrastructure.Email.EmailSettings.SectionName));
        services.AddScoped<IEmailSender, Infrastructure.Email.SmtpEmailSender>();

        // Bind InstaPaySettings
        services.Configure<Application.Payments.Models.InstaPaySettings>(configuration.GetSection(Application.Payments.Models.InstaPaySettings.SectionName));

        // Bind PayPalSettings & Register PayPal Gateway
        services.Configure<Application.Payments.Models.PayPalSettings>(configuration.GetSection(Application.Payments.Models.PayPalSettings.SectionName));
        services.AddHttpClient<IPayPalService, Infrastructure.Payments.PayPalPaymentGateway>();

        // Register DbContext as ICmsDbContext
        services.AddScoped<ICmsDbContext>(provider => provider.GetRequiredService<IdentityDbContext>());

        // Register services
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddSingleton<IAuthSettings, AuthSettingsAdapter>();
        services.AddScoped<ICertificateGenerator, Infrastructure.Certificates.QuestPdfCertificateGenerator>();
        services.AddScoped<IBackgroundJobScheduler, HangfireBackgroundJobScheduler>();
        services.AddScoped<CertificateIssuingJob>();
        services.AddScoped<OrderExpiryJob>();

        // JWT Authentication
        services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
        })
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = jwtSettings.Issuer,
                ValidAudience = jwtSettings.Audience,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.Secret))
            };
        });

        services.AddAuthorization();

        return services;
    }

    public static async Task SeedDatabaseAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        var identityContext = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var catalogContext = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var paymentsContext = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
        var learningContext = scope.ServiceProvider.GetRequiredService<LearningDbContext>();
        await MarkLegacyInitialMigrationsAsAppliedAsync(identityContext);

        await identityContext.Database.MigrateAsync();
        await catalogContext.Database.MigrateAsync();
        await paymentsContext.Database.MigrateAsync();
        await learningContext.Database.MigrateAsync();

        if (!await catalogContext.Categories.AnyAsync())
        {
            catalogContext.Categories.AddRange(
                new Category { Name = "3D Architecture Visualization", Slug = "3d-architecture-visualization", DisplayOrder = 1 },
                new Category { Name = "Interior Design", Slug = "interior-design", DisplayOrder = 2 },
                new Category { Name = "V-Ray & Corona Rendering", Slug = "rendering-vray-corona", DisplayOrder = 3 },
                new Category { Name = "Unreal Engine Architectural Visualization", Slug = "unreal-engine-archviz", DisplayOrder = 4 }
            );
            await catalogContext.SaveChangesAsync();
        }

        if (!await catalogContext.SoftwareTags.AnyAsync())
        {
            catalogContext.SoftwareTags.AddRange(
                new SoftwareTag { Name = "3ds Max", Slug = "3ds-max" },
                new SoftwareTag { Name = "Corona Renderer", Slug = "corona-renderer" },
                new SoftwareTag { Name = "V-Ray", Slug = "v-ray" },
                new SoftwareTag { Name = "Unreal Engine 5", Slug = "unreal-engine-5" },
                new SoftwareTag { Name = "Photoshop", Slug = "photoshop" },
                new SoftwareTag { Name = "SketchUp", Slug = "sketchup" }
            );
            await catalogContext.SaveChangesAsync();
        }
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in Roles.All)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole<Guid>
                {
                    Name = role,
                    NormalizedName = role.ToUpperInvariant()
                });
            }
        }
    }

    private static async Task MarkLegacyInitialMigrationsAsAppliedAsync(DbContext dbContext)
    {
        if (!await dbContext.Database.CanConnectAsync())
        {
            return;
        }

        await dbContext.Database.ExecuteSqlRawAsync("""
            IF OBJECT_ID(N'[dbo].[__EFMigrationsHistory]', N'U') IS NULL
            BEGIN
                CREATE TABLE [dbo].[__EFMigrationsHistory] (
                    [MigrationId] nvarchar(150) NOT NULL,
                    [ProductVersion] nvarchar(32) NOT NULL,
                    CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
                );
            END
            """);

        await MarkMigrationIfTableExistsAsync(dbContext, "PasswordResetOtps", "20261014004903_InitialIdentity");
        await MarkMigrationIfTableExistsAsync(dbContext, "Courses", "20261014004922_InitialCatalog");
        await MarkMigrationIfTableExistsAsync(dbContext, "Orders", "20261014004941_InitialPayments");
        await MarkMigrationIfTableExistsAsync(dbContext, "Enrollments", "20261014005005_InitialLearning");
    }

    private static Task MarkMigrationIfTableExistsAsync(DbContext dbContext, string tableName, string migrationId)
    {
        var fullTableName = $"[dbo].[{tableName}]";

        return dbContext.Database.ExecuteSqlInterpolatedAsync($"""
            IF OBJECT_ID({fullTableName}, N'U') IS NOT NULL
               AND NOT EXISTS (
                   SELECT 1
                   FROM [dbo].[__EFMigrationsHistory]
                   WHERE [MigrationId] = {migrationId})
            BEGIN
                INSERT INTO [dbo].[__EFMigrationsHistory] ([MigrationId], [ProductVersion])
                VALUES ({migrationId}, N'9.0.12');
            END
            """);
    }
}
