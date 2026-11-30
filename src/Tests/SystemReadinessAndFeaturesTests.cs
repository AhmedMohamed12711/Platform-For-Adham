using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Api.Controllers;
using Api.Middleware;
using Application.Catalog.Commands.CreateCourse;
using Application.Catalog.Commands.UpdateCourse;
using Application.Catalog.Queries.GetCourseBySlug;
using Application.Common.Interfaces;
using Application.Learning.Commands.Downloads;
using Application.Payments.Commands.PayPal;
using Domain.Catalog;
using Domain.Identity;
using Domain.Learning;
using Domain.Payments;
using FluentValidation;
using FluentValidation.Results;
using Infrastructure.Caching;
using Infrastructure.Persistence;
using Infrastructure.Storage;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Tests;

public class SystemReadinessAndFeaturesTests
{
    private sealed class FakeHostEnvironment(string environmentName) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ThreeDPlatform.Api";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public string EnvironmentName { get; set; } = environmentName;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = Path.GetTempPath();
    }

    private sealed class StubSender(Func<object, object?> handler) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            var res = handler(request);
            return Task.FromResult((TResponse)res!);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
            => Task.CompletedTask;

        public Task<object?> Send(object request, CancellationToken cancellationToken = default)
            => Task.FromResult(handler(request));

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();
    }

    // ─── 1. Course Scene Validation, Storage & Download Token Tests ──────────

    [Theory]
    [InlineData("scenes/livingroom.zip", "livingroom.zip", true)]
    [InlineData("scenes/exterior.rar", "exterior.rar", true)]
    [InlineData("scenes/bad.mp4", "bad.mp4", false)]
    [InlineData("scenes/bad.exe", "bad.exe", false)]
    [InlineData("scenes/bad.7z", "bad.7z", false)]
    public void CreateCourseValidator_ShouldOnlyAllowZipOrRarForScene(string storageKey, string fileName, bool expectedValid)
    {
        var validator = new CreateCourseCommandValidator();
        var cmd = new CreateCourseCommand(
            Guid.NewGuid(),
            "Instructor",
            "3D ArchViz Course",
            "Learn ArchViz",
            "Full description",
            Guid.NewGuid(),
            CourseLevel.Intermediate,
            1000m,
            null,
            [],
            "/uploads/images/thumb.png",
            null,
            "/uploads/images/scene-preview.png",
            storageKey,
            fileName,
            1024 * 1024);

        var result = validator.Validate(cmd);
        Assert.Equal(expectedValid, result.IsValid);
    }

    [Theory]
    [InlineData("scenes/updated.rar", "updated.rar", true)]
    [InlineData("scenes/updated.zip", "updated.zip", true)]
    [InlineData("scenes/updated.blend", "updated.blend", false)]
    public void UpdateCourseValidator_ShouldOnlyAllowZipOrRarForScene(string storageKey, string fileName, bool expectedValid)
    {
        var validator = new UpdateCourseCommandValidator();
        var cmd = new UpdateCourseCommand(
            Guid.NewGuid(),
            Guid.NewGuid(),
            null, null, null, null, null, null, null, null, null, null,
            SceneImageUrl: "/uploads/images/scene.jpg",
            SceneFileStorageKey: storageKey,
            SceneFileName: fileName,
            SceneFileSizeBytes: 2048);

        var result = validator.Validate(cmd);
        Assert.Equal(expectedValid, result.IsValid);
    }

    [Fact]
    public async Task UploadsController_UploadScene_RejectsNonArchiveAndAcceptsZip()
    {
        var tempStorage = Path.Combine(Path.GetTempPath(), $"3dplatform-test-{Guid.NewGuid():N}");
        try
        {
            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["FileStorage:BasePath"] = tempStorage
                })
                .Build();

            var controller = new UploadsController(new FakeHostEnvironment("Development"), config);

            // Reject .mp4
            await using var mp4Stream = new MemoryStream(Encoding.UTF8.GetBytes("fake-video"));
            var mp4File = new FormFile(mp4Stream, 0, mp4Stream.Length, "file", "video.mp4");
            var badResult = await controller.UploadScene(mp4File, CancellationToken.None);
            Assert.IsType<BadRequestObjectResult>(badResult);

            // Accept valid .zip
            await using var zipStream = new MemoryStream();
            using (var archive = new System.IO.Compression.ZipArchive(zipStream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("scene/villa.fbx");
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync(Encoding.UTF8.GetBytes("fbx-scene-data"));
            }
            zipStream.Position = 0;

            var zipFile = new FormFile(zipStream, 0, zipStream.Length, "file", "villa_scene.zip");
            var okResult = await controller.UploadScene(zipFile, CancellationToken.None);
            var ok = Assert.IsType<OkObjectResult>(okResult);
            var json = JsonSerializer.Serialize(ok.Value);
            Assert.Contains("scenes/", json);
            Assert.Contains("villa_scene.zip", json);

            // Reject executable masquerading as .zip (magic-byte check)
            await using var exeStream = new MemoryStream("MZfake-exe"u8.ToArray());
            var exeFile = new FormFile(exeStream, 0, exeStream.Length, "file", "malware.zip");
            var exeResult = await controller.UploadScene(exeFile, CancellationToken.None);
            Assert.IsType<BadRequestObjectResult>(exeResult);

            // Reject .zip with path traversal entry
            await using var traversalStream = new MemoryStream();
            using (var archive = new System.IO.Compression.ZipArchive(traversalStream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            {
                var entry = archive.CreateEntry("../../evil.txt");
                await using var entryStream = entry.Open();
                await entryStream.WriteAsync("evil"u8.ToArray());
            }
            traversalStream.Position = 0;
            var traversalFile = new FormFile(traversalStream, 0, traversalStream.Length, "file", "traversal.zip");
            var traversalResult = await controller.UploadScene(traversalFile, CancellationToken.None);
            Assert.IsType<BadRequestObjectResult>(traversalResult);
        }
        finally
        {
            if (Directory.Exists(tempStorage))
                Directory.Delete(tempStorage, recursive: true);
        }
    }

    [Fact]
    public async Task CourseSceneDownloadToken_GrantsEnrolledStudent_AndDeniesStranger()
    {
        var dbName = $"SceneDownload_{Guid.NewGuid()}";
        var catalogOpts = new DbContextOptionsBuilder<CatalogDbContext>().UseInMemoryDatabase(dbName).Options;
        var learningOpts = new DbContextOptionsBuilder<LearningDbContext>().UseInMemoryDatabase(dbName).Options;
        var paymentsOpts = new DbContextOptionsBuilder<PaymentsDbContext>().UseInMemoryDatabase(dbName).Options;

        await using var catalogDb = new CatalogDbContext(catalogOpts);
        await using var learningDb = new LearningDbContext(learningOpts);
        await using var paymentsDb = new PaymentsDbContext(paymentsOpts);

        var instructorId = Guid.NewGuid();
        var enrolledStudentId = Guid.NewGuid();
        var strangerId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        catalogDb.Categories.Add(new Category { Id = categoryId, Name = "ArchViz", Slug = "archviz" });
        catalogDb.Courses.Add(new Course
        {
            Id = courseId,
            Title = "Modern Villa Scene",
            Slug = "modern-villa-scene",
            Subtitle = "Sub",
            Description = "Desc",
            InstructorId = instructorId,
            InstructorName = "Adham",
            CategoryId = categoryId,
            Price = 500m,
            Status = CourseStatus.Published,
            SceneImageUrl = "/uploads/images/villa.jpg",
            SceneFileStorageKey = "scenes/villa-pack.rar",
            SceneFileName = "villa-pack.rar",
            SceneFileSizeBytes = 50_000_000
        });
        await catalogDb.SaveChangesAsync();

        learningDb.Enrollments.Add(new Enrollment
        {
            StudentId = enrolledStudentId,
            CourseId = courseId,
            CourseTitle = "Modern Villa Scene",
            CourseSlug = "modern-villa-scene",
            Source = EnrollmentSource.Purchase
        });
        await learningDb.SaveChangesAsync();

        var tokenCache = new DbDownloadTokenCache(learningDb);
        var fileStorage = new MockFileStorage();
        var handler = new DownloadTokenCommandHandler(learningDb, paymentsDb, catalogDb, tokenCache, fileStorage);

        // Stranger should be denied
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            handler.Handle(new GenerateCourseSceneDownloadTokenCommand(strangerId, courseId), CancellationToken.None));

        // Enrolled student gets valid token
        var tokenResult = await handler.Handle(
            new GenerateCourseSceneDownloadTokenCommand(enrolledStudentId, courseId),
            CancellationToken.None);

        Assert.Equal("villa-pack.rar", tokenResult.FileName);
        Assert.Equal("scenes/villa-pack.rar", tokenResult.ResourceKey);
        Assert.StartsWith("/api/progress/download/", tokenResult.DownloadUrl);

        // GetCourseBySlug exposes Scene metadata without exposing private StorageKey
        var slugHandler = new GetCourseBySlugQueryHandler(catalogDb);
        var details = await slugHandler.Handle(new GetCourseBySlugQuery("modern-villa-scene"), CancellationToken.None);
        Assert.NotNull(details);
        Assert.True(details!.HasSceneFile);
        Assert.Equal("villa-pack.rar", details.SceneFileName);
        Assert.Equal("/uploads/images/villa.jpg", details.SceneImageUrl);
    }

    // ─── 2. PayPal Primary Checkout Tests ───────────────────────────────────

    [Fact]
    public async Task OrdersController_CheckoutUsesPayPal()
    {
        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var sender = new StubSender(req =>
        {
            if (req is CreatePayPalOrderCommand)
            {
                return CreatePayPalOrderResult.Success(
                    orderId, "PP-ORDER-999", "https://paypal.com/approve/999", 500m, 10m, "OK");
            }
            return null;
        });

        var controller = new OrdersController(sender)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
                        new Claim(ClaimTypes.Email, "student@test.com")
                    ], "TestAuth"))
                }
            }
        };

        var checkoutResult = await controller.Checkout(null, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(checkoutResult);
        var payload = JsonSerializer.Serialize(ok.Value);
        Assert.Contains("PP-ORDER-999", payload);
        Assert.Contains("PayPal", payload);
    }

    [Fact]
    public async Task CapturePayPalOrder_PersistsGatewayEventId_ForWebhookIdempotency()
    {
        var dbName = $"PayPalWebhookIdem_{Guid.NewGuid()}";
        var paymentsOpts = new DbContextOptionsBuilder<PaymentsDbContext>().UseInMemoryDatabase(dbName).Options;
        var learningOpts = new DbContextOptionsBuilder<LearningDbContext>().UseInMemoryDatabase(dbName).Options;
        var catalogOpts = new DbContextOptionsBuilder<CatalogDbContext>().UseInMemoryDatabase(dbName).Options;

        await using var paymentsDb = new PaymentsDbContext(paymentsOpts);
        await using var learningDb = new LearningDbContext(learningOpts);
        await using var catalogDb = new CatalogDbContext(catalogOpts);

        var studentId = Guid.NewGuid();
        var courseId = Guid.NewGuid();
        catalogDb.Courses.Add(new Course
        {
            Id = courseId,
            Title = "V-Ray Lighting",
            Slug = "vray-lighting",
            Price = 500m,
            Status = CourseStatus.Published
        });
        await catalogDb.SaveChangesAsync();

        var order = new Order
        {
            StudentId = studentId,
            StudentEmail = "student@test.com",
            TotalBeforeDiscount = 500m,
            TotalAfterCoupon = 500m,
            Status = OrderStatus.Pending,
            Items =
            [
                new OrderItem
                {
                    CourseId = courseId,
                    CourseTitle = "V-Ray Lighting",
                    CourseSlug = "vray-lighting",
                    InstructorName = "Adham",
                    UnitPrice = 500m
                }
            ]
        };
        paymentsDb.Orders.Add(order);
        paymentsDb.Payments.Add(new Payment
        {
            OrderId = order.Id,
            Gateway = PaymentGateway.PayPal,
            GatewayRef = "PP-WH-001",
            Amount = 500m,
            Status = PaymentStatus.Pending
        });
        await paymentsDb.SaveChangesAsync();

        var handler = new CapturePayPalOrderCommandHandler(paymentsDb, learningDb, catalogDb, new FakePayPalService());

        var first = await handler.Handle(
            new CapturePayPalOrderCommand("PP-WH-001", order.Id, WebhookEventId: "WH-EVENT-123"),
            CancellationToken.None);
        Assert.True(first.Succeeded);

        var payment = await paymentsDb.Payments.FirstAsync();
        Assert.Equal("WH-EVENT-123", payment.GatewayEventId);
        Assert.Equal(1, await learningDb.Enrollments.CountAsync());

        // Duplicate webhook event must be ignored idempotently
        var duplicate = await handler.Handle(
            new CapturePayPalOrderCommand("PP-WH-001", order.Id, WebhookEventId: "WH-EVENT-123"),
            CancellationToken.None);
        Assert.True(duplicate.Succeeded);
        Assert.Contains("idempotent", duplicate.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, await learningDb.Enrollments.CountAsync());
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        var updatedCourse = await catalogDb.Courses.FirstAsync(c => c.Id == courseId);
        Assert.Equal(1, updatedCourse.EnrolledStudentsCount);
    }

    [Fact]
    public async Task ProcessPayPalWebhook_InvalidSignature_RejectsWithoutStateChange()
    {
        var senderCalled = false;
        var sender = new StubSender(_ =>
        {
            senderCalled = true;
            return null;
        });

        var controller = new WebhookController(
            sender,
            new FakeInvalidSignaturePayPalService(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WebhookController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    Request =
                    {
                        Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""{"id":"EVT-BAD","event_type":"CHECKOUT.ORDER.APPROVED","resource":{"id":"PP-1"}}"""))
                    }
                }
            }
        };

        var result = await controller.ProcessPayPalWebhook(CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(result);
        Assert.False(senderCalled);
    }

    // ─── 3. ExceptionHandlingMiddleware Tests ────────────────────────────────

    [Theory]
    [InlineData("validation", 400)]
    [InlineData("argument", 400)]
    [InlineData("unauthorized", 403)]
    [InlineData("notfound", 404)]
    [InlineData("concurrency", 409)]
    [InlineData("conflict", 409)]
    [InlineData("invalidop", 500)]
    [InlineData("http", 502)]
    [InlineData("timeout", 504)]
    [InlineData("unknown", 500)]
    public async Task ExceptionHandlingMiddleware_MapsAllExceptionsToProperProblemDetails(string kind, int expectedStatus)
    {
        Exception ex = kind switch
        {
            "validation" => new ValidationException([new ValidationFailure("Title", "Title is required")]),
            "argument" => new ArgumentException("Invalid argument"),
            "unauthorized" => new UnauthorizedAccessException("Forbidden"),
            "notfound" => new KeyNotFoundException("Missing"),
            "concurrency" => new DbUpdateConcurrencyException("Concurrency"),
            "conflict" => new Application.Common.Exceptions.ConflictException("Conflict"),
            "invalidop" => new InvalidOperationException("Internal invalid state"),
            "http" => new HttpRequestException("Upstream error"),
            "timeout" => new TimeoutException("Timed out"),
            _ => new Exception("Sensitive internal error")
        };

        var middleware = new ExceptionHandlingMiddleware(
            _ => throw ex,
            NullLogger<ExceptionHandlingMiddleware>.Instance,
            new FakeHostEnvironment("Production"));

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(expectedStatus, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        Assert.True(context.Response.Headers.ContainsKey("X-Trace-Id"));

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
        Assert.Contains("traceId", body);

        if (kind == "unknown")
        {
            // Production must not leak internal exception message
            Assert.DoesNotContain("Sensitive internal error", body);
        }
    }

    // ─── 4. DistributedCacheService Tests ────────────────────────────────────

    [Fact]
    public async Task DistributedCacheService_CachesAndInvalidatesValues()
    {
        var memoryCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var cacheService = new DistributedCacheService(memoryCache, NullLogger<DistributedCacheService>.Instance);

        var factoryCalls = 0;
        var first = await cacheService.GetOrSetAsync("test:key", _ =>
        {
            factoryCalls++;
            return Task.FromResult("cached-value");
        }, TimeSpan.FromMinutes(5));

        var second = await cacheService.GetOrSetAsync("test:key", _ =>
        {
            factoryCalls++;
            return Task.FromResult("new-value");
        }, TimeSpan.FromMinutes(5));

        Assert.Equal("cached-value", first);
        Assert.Equal("cached-value", second);
        Assert.Equal(1, factoryCalls);

        await cacheService.RemoveAsync("test:key");
        var afterRemove = await cacheService.GetAsync<string>("test:key");
        Assert.Null(afterRemove);
    }

    // ─── 5. R3: Legacy Demo User Cleanup Tests ───────────────────────────────

    [Fact]
    public async Task SeedUsersAsync_RemoveLegacyDemoUsers_LocksOutLegacyAndSeedsNewAdmin()
    {
        var dbName = $"r3-seed-{Guid.NewGuid():N}";
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<IdentityDbContext>(o =>
            o.UseInMemoryDatabase(dbName));

        services.AddIdentityCore<User>(options =>
        {
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredLength = 6;
        })
        .AddRoles<IdentityRole<Guid>>()
        .AddEntityFrameworkStores<IdentityDbContext>();

        using var sp = services.BuildServiceProvider();
        using (var setupScope = sp.CreateScope())
        {
            var roleManager = setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            foreach (var role in Roles.All)
            {
                await roleManager.CreateAsync(new IdentityRole<Guid>
                {
                    Id = Guid.NewGuid(),
                    Name = role,
                    NormalizedName = role.ToUpperInvariant()
                });
            }

            var userManager = setupScope.ServiceProvider.GetRequiredService<UserManager<User>>();
            var legacyAdmin = new User
            {
                Id = Guid.NewGuid(),
                UserName = "admin@3dplatform.com",
                Email = "admin@3dplatform.com",
                EmailConfirmed = true,
                FullName = "Legacy Admin",
                CreatedAt = DateTimeOffset.UtcNow
            };
            var createResult = await userManager.CreateAsync(legacyAdmin, "LegacyPass123!");
            Assert.True(createResult.Succeeded);
            await userManager.AddToRoleAsync(legacyAdmin, Roles.Admin);
        }

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seed:EnableDemoUsers"] = "false",
                ["Seed:RemoveLegacyDemoUsers"] = "true",
                ["Seed:AdminEmail"] = "prod-admin@example.com",
                ["Seed:AdminPassword"] = "ProdAdmin#2026!"
            })
            .Build();

        await Infrastructure.DependencyInjection.SeedUsersAsync(
            sp,
            config,
            new FakeHostEnvironment(Environments.Production));

        using var verifyScope = sp.CreateScope();
        var vUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<User>>();

        var legacy = await vUserManager.FindByEmailAsync("admin@3dplatform.com");
        Assert.NotNull(legacy);
        Assert.Equal(DateTimeOffset.MaxValue, legacy.LockoutEnd);
        Assert.False(await vUserManager.IsInRoleAsync(legacy, Roles.Admin));

        var prodAdmin = await vUserManager.FindByEmailAsync("prod-admin@example.com");
        Assert.NotNull(prodAdmin);
        Assert.True(await vUserManager.IsInRoleAsync(prodAdmin, Roles.Admin));
    }

    // ─── 6. Upload Storage & Quota Tests ─────────────────────────────────────

    [Fact]
    public void StoragePaths_ResolveBasePath_UsesConfiguredOrDefault()
    {
        var defaultConfig = new ConfigurationBuilder().Build();
        var defaultResolved = StoragePaths.ResolveBasePath(defaultConfig);
        Assert.Equal(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "App_Data", "storage")), defaultResolved);

        var customPath = Path.Combine(Path.GetTempPath(), "custom-3d-storage");
        var customConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["FileStorage:BasePath"] = customPath })
            .Build();
        Assert.Equal(Path.GetFullPath(customPath), StoragePaths.ResolveBasePath(customConfig));
    }

    [Fact]
    public async Task SqlUploadQuotaService_AndUploadsController_DoNotChargeOnValidationFailure()
    {
        var dbName = $"quota-test-{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        await using var db = new CatalogDbContext(options);
        var quotaService = new SqlUploadQuotaService(db);
        var userId = Guid.NewGuid();
        const long dailyLimit = 1024L * 1024L; // 1 MB

        // Consuming within limit succeeds; exceeding limit returns error
        Assert.Null(await quotaService.TryConsumeAsync(userId, 600_000, dailyLimit));
        var overError = await quotaService.TryConsumeAsync(userId, 500_000, dailyLimit);
        Assert.NotNull(overError);

        // Simulate rejected upload (invalid extension) via UploadsController: quota must stay at 600_000
        var controller = new UploadsController(
            new FakeHostEnvironment(Environments.Production),
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Uploads:DailyQuotaBytes"] = dailyLimit.ToString() })
                .Build(),
            fileScanner: null,
            cacheService: null,
            uploadQuotaService: quotaService);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "TestAuth"))
            }
        };

        await using var ms = new MemoryStream(new byte[1024]);
        var badFile = new FormFile(ms, 0, ms.Length, "file", "malware.exe");
        var result = await controller.UploadScene(badFile, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(result);

        var usageRow = await db.UploadQuotaUsages.FirstAsync(x => x.UserId == userId);
        Assert.Equal(600_000, usageRow.BytesUsed);
    }

    private sealed class FakeInvalidSignaturePayPalService : IPayPalService
    {
        public Task<PayPalOrderResult> CreateOrderAsync(
            Guid orderId, decimal amountInEgp, string description,
            string? customReturnUrl = null, string? customCancelUrl = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new PayPalOrderResult(true, "PP-1", "https://paypal.test", 10m, null));

        public Task<PayPalCaptureResult> CaptureOrderAsync(
            string payPalOrderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PayPalCaptureResult(true, payPalOrderId, "CAP-1", "COMPLETED", 10m, null));

        public Task<bool> VerifyWebhookSignatureAsync(
            string requestBody,
            IDictionary<string, string> headers,
            CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}

