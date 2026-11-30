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
using Microsoft.Extensions.Logging;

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
        services.AddSingleton<IFileScanner, Infrastructure.Storage.NoOpFileScanner>();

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

        // Bind PayPalSettings & Register PayPal Gateway
        services.Configure<Application.Payments.Models.PayPalSettings>(configuration.GetSection(Application.Payments.Models.PayPalSettings.SectionName));
        services.AddHttpClient<IPayPalService, Infrastructure.Payments.PayPalPaymentGateway>();

        // Register DbContext as ICmsDbContext
        services.AddScoped<ICmsDbContext>(provider => provider.GetRequiredService<IdentityDbContext>());

        // Distributed Cache (Redis-ready abstraction; uses In-Memory Distributed Cache when Redis is not configured)
        services.AddDistributedMemoryCache();
        services.AddSingleton<ICacheService, Infrastructure.Caching.DistributedCacheService>();

        // Register services
        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddSingleton<IAuthSettings, AuthSettingsAdapter>();
        services.AddScoped<IUploadQuotaService, Infrastructure.Storage.SqlUploadQuotaService>();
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

    public static async Task ApplyMigrationsAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("DatabaseMigrator");

        var contexts = new DbContext[]
        {
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>(),
            scope.ServiceProvider.GetRequiredService<CatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<PaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<LearningDbContext>()
        };

        foreach (var context in contexts)
        {
            var contextName = context.GetType().Name;
            if (!context.Database.IsRelational())
            {
                logger?.LogDebug("Skipping migrations for non-relational context {DbContext}", contextName);
                continue;
            }

            try
            {
                var pending = (await context.Database.GetPendingMigrationsAsync()).ToList();
                if (pending.Count > 0)
                {
                    logger?.LogInformation(
                        "Applying {Count} pending migration(s) for {DbContext}: {Migrations}",
                        pending.Count, contextName, string.Join(", ", pending));
                    await context.Database.MigrateAsync();
                    logger?.LogInformation("Successfully migrated {DbContext}.", contextName);
                }
                else
                {
                    logger?.LogDebug("{DbContext} is already up to date.", contextName);
                }
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "Failed to apply migrations for {DbContext}.", contextName);
                throw;
            }
        }
    }

    public static async Task SeedDatabaseAsync(
        IServiceProvider serviceProvider,
        IConfiguration? configuration = null,
        IHostEnvironment? environment = null,
        bool applyMigrations = true,
        bool seedReferenceData = true)
    {
        if (applyMigrations)
        {
            await ApplyMigrationsAsync(serviceProvider);
        }

        if (seedReferenceData)
        {
            await SeedReferenceDataAsync(serviceProvider);
        }

        await SeedUsersAsync(serviceProvider, configuration, environment);
    }

    public static async Task SeedReferenceDataAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        var catalogContext = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();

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

    public static async Task SeedUsersAsync(
        IServiceProvider serviceProvider,
        IConfiguration? configuration = null,
        IHostEnvironment? environment = null)
    {
        using var scope = serviceProvider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("UserSeeder");

        var isProduction = environment?.IsProduction() ?? false;
        var enableDemoUsers = configuration?.GetValue<bool>("Seed:EnableDemoUsers") ?? false;

        if (!isProduction && enableDemoUsers)
        {
            var demoAdminPass = configuration?["Seed:DemoAdminPassword"];
            var demoInstPass = configuration?["Seed:DemoInstructorPassword"];
            var demoStudentPass = configuration?["Seed:DemoStudentPassword"];

            if (!string.IsNullOrWhiteSpace(demoAdminPass))
            {
                await EnsureUserAsync(
                    userManager,
                    email: configuration?["Seed:DemoAdminEmail"] ?? "admin@3dplatform.com",
                    password: demoAdminPass,
                    fullName: "Platform Administrator",
                    role: Roles.Admin,
                    bio: "Head Administrator of the 3D Learning Platform");
            }

            if (!string.IsNullOrWhiteSpace(demoInstPass))
            {
                await EnsureUserAsync(
                    userManager,
                    email: configuration?["Seed:DemoInstructorEmail"] ?? "instructor@3dplatform.com",
                    password: demoInstPass,
                    fullName: "Platform Instructor",
                    role: Roles.Instructor,
                    bio: "Senior 3D Artist & Architectural Visualization Instructor");
            }

            if (!string.IsNullOrWhiteSpace(demoStudentPass))
            {
                await EnsureUserAsync(
                    userManager,
                    email: configuration?["Seed:DemoStudentEmail"] ?? "student@3dplatform.com",
                    password: demoStudentPass,
                    fullName: "Platform Student",
                    role: Roles.Student,
                    bio: null);
            }
            return;
        }

        // R3: Lock out legacy demo accounts on first production deploy
        var removeLegacyDemoUsers = configuration?.GetValue<bool>("Seed:RemoveLegacyDemoUsers") ?? false;
        if (removeLegacyDemoUsers && !enableDemoUsers)
        {
            var legacyEmails = new[]
            {
                "admin@3dplatform.com",
                "instructor@3dplatform.com",
                "student@3dplatform.com"
            };
            var lockedCount = 0;
            foreach (var email in legacyEmails)
            {
                var legacyUser = await userManager.FindByEmailAsync(email);
                if (legacyUser is not null && legacyUser.LockoutEnd != DateTimeOffset.MaxValue)
                {
                    await userManager.SetLockoutEnabledAsync(legacyUser, true);
                    await userManager.SetLockoutEndDateAsync(legacyUser, DateTimeOffset.MaxValue);
                    var roles = await userManager.GetRolesAsync(legacyUser);
                    if (roles.Count > 0)
                        await userManager.RemoveFromRolesAsync(legacyUser, roles);
                    lockedCount++;
                }
            }
            if (lockedCount > 0)
                logger?.LogWarning("R3: Locked out {Count} legacy demo account(s). Set Seed:RemoveLegacyDemoUsers=false after confirming the production admin is working.", lockedCount);
        }

        // Production / non-demo path: create initial admin from configuration if no admin exists yet
        var existingAdmins = await userManager.GetUsersInRoleAsync(Roles.Admin);
        if (existingAdmins.Count > 0)
        {
            return;
        }

        var adminEmail = configuration?["Seed:AdminEmail"];
        var adminPassword = configuration?["Seed:AdminPassword"];

        if (!string.IsNullOrWhiteSpace(adminEmail) && !string.IsNullOrWhiteSpace(adminPassword))
        {
            await EnsureUserAsync(
                userManager,
                email: adminEmail,
                password: adminPassword,
                fullName: "Platform Administrator",
                role: Roles.Admin,
                bio: "Initial Platform Administrator");

            logger?.LogInformation("Initial admin account created for {AdminEmail}. Please change the password on first login.", adminEmail);
        }
        else
        {
            logger?.LogWarning("No admin user exists and Seed:AdminEmail / Seed:AdminPassword are not configured. Skipping user seeding.");
        }
    }

    private static async Task EnsureUserAsync(
        UserManager<User> userManager,
        string email,
        string password,
        string fullName,
        string role,
        string? bio)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user == null)
        {
            user = new User
            {
                Id = Guid.NewGuid(),
                UserName = email,
                Email = email,
                EmailConfirmed = true,
                FullName = fullName,
                Bio = bio,
                CreatedAt = DateTimeOffset.UtcNow
            };

            var createResult = await userManager.CreateAsync(user, password);
            if (createResult.Succeeded)
            {
                await userManager.AddToRoleAsync(user, role);
            }
        }
        else
        {
            if (!await userManager.IsInRoleAsync(user, role))
            {
                await userManager.AddToRoleAsync(user, role);
            }
        }
    }
}
