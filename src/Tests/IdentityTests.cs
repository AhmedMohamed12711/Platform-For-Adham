using Application.Common.Interfaces;
using Application.Identity.Commands.Login;
using Application.Identity.Commands.Register;
using Application.Identity.Commands.ChangePassword;
using Application.Identity.Commands.UpdateProfile;
using Domain.Identity;
using Infrastructure.Identity;
using Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Tests;

/// <summary>Simple in-memory IAuthSettings for testing.</summary>
internal class TestAuthSettings : IAuthSettings
{
    public int RefreshTokenExpiryInDays => 7;
}

public class IdentityTests
{
    private ServiceProvider BuildServiceProvider(string dbName)
    {
        var services = new ServiceCollection();

        services.AddLogging();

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
            .AddEntityFrameworkStores<IdentityDbContext>();

        services.Configure<JwtSettings>(options =>
        {
            options.Secret = "SuperSecretKeyFor3DPlatformLearningSystem2026!";
            options.Issuer = "3DPlatformAPI";
            options.Audience = "3DPlatformClient";
            options.ExpiryInMinutes = 60;
            options.RefreshTokenExpiryInDays = 7;
        });

        services.AddScoped<IJwtTokenGenerator, JwtTokenGenerator>();
        services.AddScoped<IIdentityDbContext>(provider => provider.GetRequiredService<IdentityDbContext>());
        services.AddSingleton<IAuthSettings, TestAuthSettings>();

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
    public async Task Register_WithValidData_ShouldCreateUserAndAssignStudentRole()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var provider = BuildServiceProvider(dbName);
        await SeedRolesAsync(provider);

        using var scope = provider.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var handler = new RegisterCommandHandler(userManager);

        var command = new RegisterCommand("student@3dplatform.com", "Password123!", "Adham Student");

        // Act
        var result = await handler.Handle(command, CancellationToken.None);

        // Assert
        Assert.True(result.Succeeded);
        Assert.NotNull(result.UserId);

        var createdUser = await userManager.FindByEmailAsync("student@3dplatform.com");
        Assert.NotNull(createdUser);
        Assert.Equal("Adham Student", createdUser.FullName);

        var roles = await userManager.GetRolesAsync(createdUser);
        Assert.Contains(Roles.Student, roles);
    }

    [Fact]
    public async Task Login_WithValidCredentials_ShouldReturnJwtAndRefreshToken()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var provider = BuildServiceProvider(dbName);
        await SeedRolesAsync(provider);

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            await regHandler.Handle(new RegisterCommand("user@3dplatform.com", "Password123!", "Test User"), CancellationToken.None);
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var tokenGen = scope.ServiceProvider.GetRequiredService<IJwtTokenGenerator>();
            var identityDb = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var authSettings = scope.ServiceProvider.GetRequiredService<IAuthSettings>();
            var loginHandler = new LoginCommandHandler(userManager, tokenGen, identityDb, authSettings);

            // Act
            var loginResult = await loginHandler.Handle(new LoginCommand("user@3dplatform.com", "Password123!"), CancellationToken.None);

            // Assert
            Assert.True(loginResult.Succeeded);
            Assert.NotNull(loginResult.AccessToken);
            Assert.NotEmpty(loginResult.AccessToken);
            Assert.NotNull(loginResult.RefreshToken);
            Assert.NotEmpty(loginResult.RefreshToken);
            Assert.NotNull(loginResult.RefreshTokenExpiresAt);
            Assert.NotNull(loginResult.User);
            Assert.Equal("user@3dplatform.com", loginResult.User.Email);
            Assert.Contains(Roles.Student, loginResult.User.Roles);
        }
    }

    [Fact]
    public async Task Login_WithInvalidPassword_ShouldFail()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var provider = BuildServiceProvider(dbName);
        await SeedRolesAsync(provider);

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            await regHandler.Handle(new RegisterCommand("user2@3dplatform.com", "Password123!", "Test User 2"), CancellationToken.None);
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var tokenGen = scope.ServiceProvider.GetRequiredService<IJwtTokenGenerator>();
            var identityDb = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
            var authSettings = scope.ServiceProvider.GetRequiredService<IAuthSettings>();
            var loginHandler = new LoginCommandHandler(userManager, tokenGen, identityDb, authSettings);

            // Act
            var loginResult = await loginHandler.Handle(new LoginCommand("user2@3dplatform.com", "WrongPassword!"), CancellationToken.None);

            // Assert
            Assert.False(loginResult.Succeeded);
            Assert.Null(loginResult.AccessToken);
            Assert.Contains("Invalid email or password.", loginResult.Errors);
        }
    }

    [Fact]
    public async Task ChangePassword_WithValidOldPassword_ShouldSucceed()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var provider = BuildServiceProvider(dbName);
        await SeedRolesAsync(provider);

        Guid userId;
        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            var regResult = await regHandler.Handle(new RegisterCommand("change@3dplatform.com", "OldPass123!", "Change User"), CancellationToken.None);
            userId = regResult.UserId!.Value;
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var handler = new ChangePasswordCommandHandler(userManager);

            // Act
            var result = await handler.Handle(new ChangePasswordCommand(userId, "OldPass123!", "NewPass456!"), CancellationToken.None);

            // Assert
            Assert.True(result.Succeeded);

            // Verify new password works
            var user = await userManager.FindByIdAsync(userId.ToString());
            Assert.True(await userManager.CheckPasswordAsync(user!, "NewPass456!"));
        }
    }

    [Fact]
    public async Task UpdateProfile_ShouldUpdateOnlyProvidedFields()
    {
        // Arrange
        var dbName = Guid.NewGuid().ToString();
        var provider = BuildServiceProvider(dbName);
        await SeedRolesAsync(provider);

        Guid userId;
        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var regHandler = new RegisterCommandHandler(userManager);
            var regResult = await regHandler.Handle(new RegisterCommand("profile@3dplatform.com", "Password123!", "Original Name"), CancellationToken.None);
            userId = regResult.UserId!.Value;
        }

        using (var scope = provider.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var handler = new UpdateProfileCommandHandler(userManager);

            // Act — update only FullName, leave AvatarUrl and Bio as null (unchanged)
            var result = await handler.Handle(new UpdateProfileCommand(userId, "Updated Name", null, null), CancellationToken.None);

            // Assert
            Assert.Equal("Updated Name", result.FullName);
            Assert.Null(result.AvatarUrl); // Was null, stays null
        }
    }
}
