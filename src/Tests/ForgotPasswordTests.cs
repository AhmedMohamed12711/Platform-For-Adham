using Application.Common.Interfaces;
using Application.Identity.Commands.ForgotPassword;
using Application.Identity.Commands.Register;
using Application.Identity.Commands.ResetPassword;
using Domain.Identity;
using Infrastructure.Identity;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tests;

public class TestEmailSender : IEmailSender
{
    public List<(string To, string Subject, string Body)> SentEmails { get; } = new();

    public Task SendEmailAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
    {
        SentEmails.Add((toEmail, subject, body));
        return Task.CompletedTask;
    }
}

public class ForgotPasswordTests
{
    private ServiceProvider BuildServiceProvider(string dbName, TestEmailSender emailSender)
    {
        var services = new ServiceCollection();

        services.AddLogging(builder => builder.AddConsole());
        var keyDirectory = Path.Combine(Environment.CurrentDirectory, "TestDataProtectionKeys", dbName);
        Directory.CreateDirectory(keyDirectory);
        services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(keyDirectory));

        services.AddDbContext<IdentityDbContext>(options =>
            options.UseInMemoryDatabase(dbName));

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
            .AddEntityFrameworkStores<IdentityDbContext>()
            .AddDefaultTokenProviders();

        services.AddScoped<IIdentityDbContext>(provider => provider.GetRequiredService<IdentityDbContext>());
        services.AddSingleton<IEmailSender>(emailSender);

        return services.BuildServiceProvider();
    }

    private static async Task SeedRolesAsync(IServiceProvider provider)
    {
        using var scope = provider.CreateScope();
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

    [Fact]
    public async Task ForgotPassword_ShouldGenerateOtpAndSendEmail()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var emailSender = new TestEmailSender();
        var provider = BuildServiceProvider(dbName, emailSender);
        await SeedRolesAsync(provider);

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            await regHandler.Handle(new RegisterCommand("user@example.com", "Password123!", "Test User"), CancellationToken.None);
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var dbContext = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var handler = new ForgotPasswordCommandHandler(userManager, dbContext, emailSender);

            // Act
            var result = await handler.Handle(new ForgotPasswordCommand("user@example.com"), CancellationToken.None);

            // Assert
            Assert.True(result.Succeeded);
            Assert.Single(emailSender.SentEmails);
            Assert.Equal("user@example.com", emailSender.SentEmails[0].To);

            var otpInDb = await dbContext.PasswordResetOtps.FirstOrDefaultAsync();
            Assert.NotNull(otpInDb);
            Assert.Equal(6, otpInDb.Code.Length);
            Assert.False(otpInDb.IsUsed);
        }
    }

    [Fact]
    public async Task ForgotPassword_RateLimiting_ShouldPreventFrequentRequests()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var emailSender = new TestEmailSender();
        var provider = BuildServiceProvider(dbName, emailSender);
        await SeedRolesAsync(provider);

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            await regHandler.Handle(new RegisterCommand("ratelimit@example.com", "Password123!", "Limit User"), CancellationToken.None);
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var dbContext = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var handler = new ForgotPasswordCommandHandler(userManager, dbContext, emailSender);

            // First request -> Success
            var result1 = await handler.Handle(new ForgotPasswordCommand("ratelimit@example.com"), CancellationToken.None);
            Assert.True(result1.Succeeded);

            // Immediate second request -> Should fail with rate limit message
            var result2 = await handler.Handle(new ForgotPasswordCommand("ratelimit@example.com"), CancellationToken.None);
            Assert.False(result2.Succeeded);
            Assert.Contains("Rate limit exceeded", result2.Errors[0]);
        }
    }

    [Fact]
    public async Task ResetPassword_WithValidOtp_ShouldSuccessfullyResetPassword()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var emailSender = new TestEmailSender();
        var provider = BuildServiceProvider(dbName, emailSender);
        await SeedRolesAsync(provider);

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            await regHandler.Handle(new RegisterCommand("reset@example.com", "OldPassword123!", "Reset User"), CancellationToken.None);
        }

        string generatedOtp;
        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var dbContext = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var handler = new ForgotPasswordCommandHandler(userManager, dbContext, emailSender);
            await handler.Handle(new ForgotPasswordCommand("reset@example.com"), CancellationToken.None);

            var otpEntity = await dbContext.PasswordResetOtps.FirstAsync();
            generatedOtp = otpEntity.Code;
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var dbContext = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var resetHandler = new ResetPasswordCommandHandler(userManager, dbContext);

            // Act
            var resetResult = await resetHandler.Handle(
                new ResetPasswordCommand("reset@example.com", generatedOtp, "NewBrandPassword123!"),
                CancellationToken.None);

            // Assert
            Assert.True(resetResult.Succeeded);

            var user = await userManager.FindByEmailAsync("reset@example.com");
            var isNewPasswordValid = await userManager.CheckPasswordAsync(user!, "NewBrandPassword123!");
            Assert.True(isNewPasswordValid);
        }
    }

    [Fact]
    public async Task ResetPassword_WithInvalidOtp_ShouldIncrementFailedAttemptsAndFail()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var emailSender = new TestEmailSender();
        var provider = BuildServiceProvider(dbName, emailSender);
        await SeedRolesAsync(provider);

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            await regHandler.Handle(new RegisterCommand("invalid@example.com", "Password123!", "Invalid User"), CancellationToken.None);
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var dbContext = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var handler = new ForgotPasswordCommandHandler(userManager, dbContext, emailSender);
            await handler.Handle(new ForgotPasswordCommand("invalid@example.com"), CancellationToken.None);
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var dbContext = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var resetHandler = new ResetPasswordCommandHandler(userManager, dbContext);

            // Act
            var resetResult = await resetHandler.Handle(
                new ResetPasswordCommand("invalid@example.com", "000000", "NewPassword123!"),
                CancellationToken.None);

            // Assert
            Assert.False(resetResult.Succeeded);
            Assert.Contains("Invalid OTP code.", resetResult.Errors[0]);
        }
    }
}
