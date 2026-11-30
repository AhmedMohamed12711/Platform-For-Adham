using Application.Common.Interfaces;
using Application.Payments.Commands.AddToCart;
using Application.Payments.Commands.PayPal;
using Domain.Catalog;
using Domain.Payments;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Testcontainers.MsSql;

namespace Tests.Integration;

/// <summary>
/// P1-12: Real-database integration tests that run against SQL Server (Testcontainers).
/// These tests exercise the relational branches (unique indexes, transactions,
/// idempotency) that InMemory cannot cover.
/// Each test class shares one SQL Server container per collection to keep runtime
/// reasonable; migrations run once in the fixture, and each test uses unique IDs.
/// </summary>
[Collection("SqlServer")]
public class PayPalCheckoutIntegrationTests(SqlServerFixture fixture) : IAsyncLifetime
{
    private ServiceProvider? _sp;

    public Task InitializeAsync()
    {
        _sp = fixture.BuildServiceProvider();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_sp is not null)
            await _sp.DisposeAsync();
    }

    // ─── Helpers ───────────────────────────────────────────────────────────────

    private async Task SeedCatalogCourse(Guid courseId, decimal price, decimal? discountPrice = null)
    {
        using var scope = _sp!.CreateScope();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

        // Category is seeded once in SqlServerFixture.InitializeAsync to avoid parallel-insert race.
        if (!await catalogDb.Courses.AnyAsync(c => c.Id == courseId))
        {
            catalogDb.Courses.Add(new Course
            {
                Id = courseId,
                Title = "SQL Test Course",
                Slug = $"sql-test-{courseId:N}",
                Subtitle = "sub",
                Description = "desc",
                InstructorId = Guid.NewGuid(),
                InstructorName = "Instructor",
                CategoryId = SqlServerFixture.DefaultCategoryId,
                Price = price,
                DiscountPrice = discountPrice,
                Status = CourseStatus.Published
            });
            await catalogDb.SaveChangesAsync();
        }
    }

    private async Task AddToCart(Guid studentId, Guid courseId)
    {
        using var scope = _sp!.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        await new AddToCartCommandHandler(paymentsDb, learningDb, catalogDb).Handle(
            new AddToCartCommand(studentId, courseId), CancellationToken.None);
    }

    private static IPayPalService MakePayPal() => new StubPayPalService();

    // ─── Tests ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Single-commit checkout: on PayPal API success, one Order + one Payment row
    /// are written atomically and the cart is cleared in the same commit.
    /// </summary>
    [Fact]
    public async Task Checkout_PayPalSuccess_WritesOrderAndPaymentAtomically()
    {
        var studentId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        await SeedCatalogCourse(courseId, 200m);
        await AddToCart(studentId, courseId);

        using var scope = _sp!.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

        var result = await new CreatePayPalOrderCommandHandler(
            paymentsDb, learningDb, catalogDb, MakePayPal()).Handle(
            new CreatePayPalOrderCommand(studentId, "student@test.com"),
            CancellationToken.None);

        Assert.True(result.Succeeded, string.Join(", ", result.Errors));

        using var verifyScope = _sp!.CreateScope();
        var vDb = verifyScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var order = await vDb.Orders.Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == result.OrderId);

        Assert.NotNull(order);
        Assert.Equal(OrderStatus.Pending, order!.Status);
        Assert.Single(order.Items);

        var payment = await vDb.Payments.FirstOrDefaultAsync(p => p.OrderId == order.Id);
        Assert.NotNull(payment);
        Assert.Equal(PaymentStatus.Pending, payment!.Status);

        var cart = await vDb.Carts.Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == studentId);
        Assert.True(cart == null || !cart.Items.Any(), "Cart items must be empty after checkout.");
    }

    /// <summary>
    /// PayPal API failure leaves nothing behind: no Order, no Payment, no cart change.
    /// </summary>
    [Fact]
    public async Task Checkout_PayPalFailure_LeavesNothingBehind()
    {
        var studentId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        await SeedCatalogCourse(courseId, 300m);
        await AddToCart(studentId, courseId);

        using var scope = _sp!.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

        var failingPayPal = new StubPayPalService(failCreate: true) as IPayPalService;
        var result = await new CreatePayPalOrderCommandHandler(
            paymentsDb, learningDb, catalogDb, failingPayPal).Handle(
            new CreatePayPalOrderCommand(studentId, "student@test.com"),
            CancellationToken.None);

        Assert.False(result.Succeeded);

        using var verifyScope = _sp!.CreateScope();
        var vDb = verifyScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var orderCount = await vDb.Orders.CountAsync(o => o.StudentId == studentId);
        Assert.Equal(0, orderCount);

        var cart = await vDb.Carts.Include(c => c.Items)
            .FirstOrDefaultAsync(c => c.StudentId == studentId);
        Assert.NotNull(cart);
        Assert.True(cart!.Items.Any(), "Cart items must remain on PayPal failure.");
    }

    /// <summary>
    /// CapturePayPalOrder idempotency: capturing twice with the same PayPal order ID
    /// results in exactly one Paid order and one Enrollment row.
    /// </summary>
    [Fact]
    public async Task Capture_CalledTwiceWithSamePayPalOrderId_GrantsEnrollmentOnce()
    {
        var studentId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        await SeedCatalogCourse(courseId, 150m);
        await AddToCart(studentId, courseId);

        Guid orderId;
        string payPalOrderId;
        using (var scope = _sp!.CreateScope())
        {
            var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var payPal     = MakePayPal();

            var createResult = await new CreatePayPalOrderCommandHandler(
                paymentsDb, learningDb, catalogDb, payPal).Handle(
                new CreatePayPalOrderCommand(studentId, "student@test.com"),
                CancellationToken.None);

            Assert.True(createResult.Succeeded, string.Join(", ", createResult.Errors));
            orderId     = createResult.OrderId!.Value;
            payPalOrderId = createResult.PayPalOrderId!;
        }

        // Capture #1
        using (var scope = _sp!.CreateScope())
        {
            var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var r1 = await new CapturePayPalOrderCommandHandler(
                paymentsDb, learningDb, catalogDb, MakePayPal(), null).Handle(
                new CapturePayPalOrderCommand(payPalOrderId, orderId, $"EVT-{orderId}"),
                CancellationToken.None);
            Assert.True(r1.Succeeded, string.Join(", ", r1.Errors));
        }

        // Capture #2 (duplicate webhook / retry)
        using (var scope = _sp!.CreateScope())
        {
            var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var r2 = await new CapturePayPalOrderCommandHandler(
                paymentsDb, learningDb, catalogDb, MakePayPal(), null).Handle(
                new CapturePayPalOrderCommand(payPalOrderId, orderId, $"EVT-{orderId}"),
                CancellationToken.None);
            Assert.True(r2.Succeeded, string.Join(", ", r2.Errors));
        }

        using var verifyScope = _sp!.CreateScope();
        var lDb = verifyScope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var enrollmentCount = await lDb.Enrollments.CountAsync(
            e => e.StudentId == studentId && e.CourseId == courseId);
        Assert.Equal(1, enrollmentCount);

        var pDb = verifyScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var order = await pDb.Orders.FirstAsync(o => o.Id == orderId);
        Assert.Equal(OrderStatus.Paid, order.Status);

        var cDb = verifyScope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var course = await cDb.Courses.FirstAsync(c => c.Id == courseId);
        Assert.Equal(1, course.EnrolledStudentsCount);
    }

    /// <summary>
    /// Concurrent duplicate webhook: two tasks racing with the same WebhookEventId
    /// must both return success, produce exactly one Enrollment, increment count once,
    /// and never throw an unhandled exception.
    /// </summary>
    [Fact]
    public async Task Capture_ConcurrentDuplicateWebhook_GrantsEnrollmentOnceWithoutException()
    {
        var studentId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        await SeedCatalogCourse(courseId, 180m);
        await AddToCart(studentId, courseId);

        Guid orderId;
        string payPalOrderId;
        using (var scope = _sp!.CreateScope())
        {
            var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            var createResult = await new CreatePayPalOrderCommandHandler(
                paymentsDb, learningDb, catalogDb, MakePayPal()).Handle(
                new CreatePayPalOrderCommand(studentId, "student@test.com"),
                CancellationToken.None);

            Assert.True(createResult.Succeeded, string.Join(", ", createResult.Errors));
            orderId = createResult.OrderId!.Value;
            payPalOrderId = createResult.PayPalOrderId!;
        }

        var sharedEventId = $"WH-CONCURRENT-{orderId:N}";
        var barrier = new SemaphoreSlim(0, 2);

        async Task<CapturePayPalOrderResult> RunCaptureAsync()
        {
            using var scope = _sp!.CreateScope();
            var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            var handler = new CapturePayPalOrderCommandHandler(
                paymentsDb, learningDb, catalogDb, MakePayPal(), null);

            await barrier.WaitAsync();
            return await handler.Handle(
                new CapturePayPalOrderCommand(payPalOrderId, orderId, sharedEventId),
                CancellationToken.None);
        }

        var task1 = Task.Run(RunCaptureAsync);
        var task2 = Task.Run(RunCaptureAsync);
        barrier.Release(2);

        var results = await Task.WhenAll(task1, task2);
        Assert.All(results, r => Assert.True(r.Succeeded, string.Join(", ", r.Errors)));

        using var verifyScope = _sp!.CreateScope();
        var lDb = verifyScope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        Assert.Equal(1, await lDb.Enrollments.CountAsync(e => e.StudentId == studentId && e.CourseId == courseId));

        var cDb = verifyScope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var course = await cDb.Courses.FirstAsync(c => c.Id == courseId);
        Assert.Equal(1, course.EnrolledStudentsCount);
    }

    /// <summary>
    /// Enrollment unique index: attempting to enroll the same student in the same course
    /// twice must not produce duplicate enrollment rows.
    /// </summary>
    [Fact]
    public async Task Enrollment_UniqueIndex_PreventsDoubleEnrollment()
    {
        var studentId = Guid.NewGuid();
        var courseId = Guid.NewGuid();

        await SeedCatalogCourse(courseId, 100m);

        using var scope = _sp!.CreateScope();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb  = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();

        var order = new Order
        {
            StudentId = studentId,
            StudentEmail = "student@test.com",
            Status = OrderStatus.Paid,
            PaidAt = DateTime.UtcNow,
            TotalBeforeDiscount = 100m,
            TotalAfterCoupon = 100m,
            Items =
            {
                new OrderItem
                {
                    CourseId = courseId,
                    CourseTitle = "SQL Test Course",
                    CourseSlug = $"sql-test-{courseId:N}",
                    InstructorName = "Instructor",
                    UnitPrice = 100m
                }
            }
        };
        paymentsDb.Orders.Add(order);
        await paymentsDb.SaveChangesAsync();

        var svc = new Application.Payments.Services.EnrollmentService(
            learningDb, catalogDb, paymentsDb);

        // First grant
        await svc.GrantAsync(order, EnrollmentSource.Purchase, clearCart: false, CancellationToken.None);
        await learningDb.SaveChangesAsync();

        // Second grant (simulates duplicate webhook)
        await svc.GrantAsync(order, EnrollmentSource.Purchase, clearCart: false, CancellationToken.None);
        await learningDb.SaveChangesAsync();

        var count = await learningDb.Enrollments.CountAsync(
            e => e.StudentId == studentId && e.CourseId == courseId);
        Assert.Equal(1, count);
    }

    /// <summary>
    /// Atomic SQL quota check: two parallel uploads racing for the remaining daily quota
    /// must allow at most one to succeed and never exceed the daily limit.
    /// </summary>
    [Fact]
    public async Task UploadQuota_ConcurrentRequests_AtomicSqlUpdateNeverExceedsLimit()
    {
        var userId = Guid.NewGuid();
        const long dailyLimit = 100L * 1024 * 1024; // 100 MB
        const long uploadSize = 60L * 1024 * 1024;  // 60 MB each -> 120 MB total

        var barrier = new SemaphoreSlim(0, 2);

        async Task<string?> RunQuotaAttemptAsync()
        {
            using var scope = _sp!.CreateScope();
            var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var svc = new Infrastructure.Storage.SqlUploadQuotaService(catalogDb);
            await barrier.WaitAsync();
            return await svc.TryConsumeAsync(userId, uploadSize, dailyLimit);
        }

        var t1 = Task.Run(RunQuotaAttemptAsync);
        var t2 = Task.Run(RunQuotaAttemptAsync);
        barrier.Release(2);

        var results = await Task.WhenAll(t1, t2);
        Assert.Single(results, r => r is null);
        Assert.Single(results, r => r is not null);

        using var verifyScope = _sp!.CreateScope();
        var cDb = verifyScope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var row = await cDb.UploadQuotaUsages.FirstAsync(x => x.UserId == userId);
        Assert.Equal(uploadSize, row.BytesUsed);
    }
}

// ─── Shared Fixture & Collection ───────────────────────────────────────────────

[CollectionDefinition("SqlServer")]
public class SqlServerCollection : ICollectionFixture<SqlServerFixture> { }

/// <summary>
/// One MsSqlContainer per test-run (shared across the collection).
/// Applies EF migrations once during fixture initialization.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    /// <summary>Shared category used by all tests to satisfy Course FK.</summary>
    public static readonly Guid DefaultCategoryId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");

    private MsSqlContainer? _container;
    private string _connectionString = string.Empty;
    public string ConnectionString => _connectionString;

    public async Task InitializeAsync()
    {
        _container = new MsSqlBuilder()
            .WithPassword("Test_Pa$$w0rd_123")
            .Build();
        await _container.StartAsync();
        _connectionString = _container.GetConnectionString();

        using var sp = BuildServiceProvider();
        using var scope = sp.CreateScope();
        await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<LearningDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();

        // Seed shared reference data once so parallel tests don't race on FK inserts
        var catalogDb = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        if (!await catalogDb.Categories.AnyAsync(c => c.Id == DefaultCategoryId))
        {
            catalogDb.Categories.Add(new Category
            {
                Id = DefaultCategoryId,
                Name = "3D Architecture",
                Slug = "3d-architecture"
            });
            await catalogDb.SaveChangesAsync();
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }

    /// <summary>Builds a ServiceProvider connected to the shared SQL Server container.</summary>
    public ServiceProvider BuildServiceProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Warning));

        services.AddDbContext<PaymentsDbContext>(o => o.UseSqlServer(_connectionString,
            b => b.MigrationsAssembly(typeof(PaymentsDbContext).Assembly.FullName)));
        services.AddDbContext<LearningDbContext>(o => o.UseSqlServer(_connectionString,
            b => b.MigrationsAssembly(typeof(LearningDbContext).Assembly.FullName)));
        services.AddDbContext<CatalogDbContext>(o => o.UseSqlServer(_connectionString,
            b => b.MigrationsAssembly(typeof(CatalogDbContext).Assembly.FullName)));
        services.AddDbContext<IdentityDbContext>(o => o.UseSqlServer(_connectionString,
            b => b.MigrationsAssembly(typeof(IdentityDbContext).Assembly.FullName)));

        services.AddScoped<IPaymentsDbContext>(p => p.GetRequiredService<PaymentsDbContext>());
        services.AddScoped<ILearningDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<ILearningProgressDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<ICatalogDbContext>(p => p.GetRequiredService<CatalogDbContext>());
        services.AddScoped<IIdentityDbContext>(p => p.GetRequiredService<IdentityDbContext>());

        return services.BuildServiceProvider();
    }
}

// ─── Stubs ─────────────────────────────────────────────────────────────────────

file sealed class StubPayPalService(bool failCreate = false) : IPayPalService
{
    public Task<PayPalOrderResult> CreateOrderAsync(
        Guid orderId, decimal amountInEgp, string description,
        string? customReturnUrl = null, string? customCancelUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (failCreate)
            return Task.FromResult(new PayPalOrderResult(false, null, null, 0, "Simulated PayPal failure."));

        return Task.FromResult(new PayPalOrderResult(
            true, $"PP-{orderId:N}", "https://paypal.test/approve", Math.Round(amountInEgp / 50m, 2), null));
    }

    public Task<PayPalCaptureResult> CaptureOrderAsync(
        string payPalOrderId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PayPalCaptureResult(
            true, payPalOrderId, $"CAP-{payPalOrderId}", "COMPLETED", 10m, null));

    public Task<bool> VerifyWebhookSignatureAsync(
        string requestBody, IDictionary<string, string> headers,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(true);
}
