using Application.Common.Interfaces;
using Application.Payments.Commands.PayPal;
using Application.Payments.Models;
using Domain.Catalog;
using Domain.Payments;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tests;

public class FakePayPalService : IPayPalService
{
    public bool ShouldFailCreate { get; set; }
    public bool ShouldFailCapture { get; set; }
    public string MockApprovalUrl { get; set; } = "https://www.sandbox.paypal.com/checkoutnow?token=TEST_TOKEN_123";
    public string MockPayPalOrderId { get; set; } = "PAYPAL-ORDER-123";
    public string MockCaptureId { get; set; } = "CAPTURE-456";

    public Task<PayPalOrderResult> CreateOrderAsync(
        Guid orderId,
        decimal amountInEgp,
        string description,
        string? customReturnUrl = null,
        string? customCancelUrl = null,
        CancellationToken cancellationToken = default)
    {
        if (ShouldFailCreate)
        {
            return Task.FromResult(new PayPalOrderResult(false, null, null, 0, "PayPal API error"));
        }

        var amountInUsd = Math.Round(amountInEgp / 50.0m, 2);
        return Task.FromResult(new PayPalOrderResult(true, MockPayPalOrderId, MockApprovalUrl, amountInUsd, null));
    }

    public Task<PayPalCaptureResult> CaptureOrderAsync(
        string payPalOrderId,
        CancellationToken cancellationToken = default)
    {
        if (ShouldFailCapture)
        {
            return Task.FromResult(new PayPalCaptureResult(false, payPalOrderId, null, "FAILED", 0, "Card declined"));
        }

        return Task.FromResult(new PayPalCaptureResult(true, payPalOrderId, MockCaptureId, "COMPLETED", 20.0m, null));
    }

    public Task<bool> VerifyWebhookSignatureAsync(
        string requestBody,
        IDictionary<string, string> headers,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(true);
    }
}

public class PayPalPaymentTests
{
    private static readonly Guid Student1 = Guid.Parse("11111111-aaaa-bbbb-cccc-111111111111");
    private static readonly Guid Course1 = Guid.Parse("33333333-aaaa-bbbb-cccc-333333333333");
    private static readonly Guid Course2 = Guid.Parse("44444444-aaaa-bbbb-cccc-444444444444");

    private (ServiceProvider sp, FakePayPalService fakePayPal) BuildServiceProvider(string dbName)
    {
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole());
        services.AddDbContext<PaymentsDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<LearningDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<CatalogDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddDbContext<IdentityDbContext>(o => o.UseInMemoryDatabase(dbName));

        services.AddScoped<IPaymentsDbContext>(p => p.GetRequiredService<PaymentsDbContext>());
        services.AddScoped<ILearningDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<ILearningProgressDbContext>(p => p.GetRequiredService<LearningDbContext>());
        services.AddScoped<ICatalogDbContext>(p => p.GetRequiredService<CatalogDbContext>());
        services.AddScoped<IIdentityDbContext>(p => p.GetRequiredService<IdentityDbContext>());

        var fakePayPal = new FakePayPalService();
        services.AddSingleton<IPayPalService>(fakePayPal);

        services.Configure<PayPalSettings>(opt =>
        {
            opt.ClientId = "TEST_CLIENT_ID";
            opt.ClientSecret = "TEST_CLIENT_SECRET";
            opt.Mode = "Sandbox";
            opt.Currency = "USD";
            opt.EgpToUsdRate = 50.0m;
        });

        return (services.BuildServiceProvider(), fakePayPal);
    }

    private static async Task SeedCourse(IServiceProvider sp, Guid courseId, string title, decimal price)
    {
        using var scope = sp.CreateScope();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        catalogDb.Courses.Add(new Course
        {
            Id = courseId,
            Title = title,
            Slug = title.ToLower().Replace(" ", "-"),
            Price = price,
            Status = CourseStatus.Published,
            InstructorId = Guid.NewGuid(),
            InstructorName = "Adham Tarek"
        });
        await catalogDb.SaveChangesAsync();
    }

    private static async Task SeedCart(IServiceProvider sp, Guid studentId, Guid courseId, decimal price)
    {
        using var scope = sp.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var cart = new Cart
        {
            StudentId = studentId,
            CreatedAt = DateTime.UtcNow
        };
        cart.Items.Add(new CartItem
        {
            CourseId = courseId,
            CourseTitle = "Test Course",
            Price = price
        });
        paymentsDb.Carts.Add(cart);
        await paymentsDb.SaveChangesAsync();
    }

    [Fact]
    public async Task CreatePayPalOrder_ValidCart_CreatesOrderAndReturnsApprovalUrl()
    {
        var (sp, _) = BuildServiceProvider(nameof(CreatePayPalOrder_ValidCart_CreatesOrderAndReturnsApprovalUrl));
        await SeedCourse(sp, Course1, "ArchViz 3D", 1000m);
        await SeedCart(sp, Student1, Course1, 1000m);

        using var scope = sp.CreateScope();
        var handler = new CreatePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        var result = await handler.Handle(
            new CreatePayPalOrderCommand(Student1, "student@test.com"),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.OrderId);
        Assert.Equal("PAYPAL-ORDER-123", result.PayPalOrderId);
        Assert.Contains("paypal.com", result.ApprovalUrl);
        Assert.Equal(1000m, result.TotalAfterCoupon);
        Assert.Equal(20m, result.AmountInUsd); // 1000 / 50 = 20

        // Verify order in database
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var order = await paymentsDb.Orders.Include(o => o.Payments).FirstOrDefaultAsync(o => o.Id == result.OrderId.Value);
        Assert.NotNull(order);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Single(order.Payments);
        Assert.Equal(PaymentGateway.PayPal, order.Payments.First().Gateway);
        Assert.Equal(PaymentStatus.Pending, order.Payments.First().Status);

        // Verify cart is cleared
        var cart = await paymentsDb.Carts.Include(c => c.Items).FirstOrDefaultAsync(c => c.StudentId == Student1);
        Assert.NotNull(cart);
        Assert.Empty(cart.Items);
    }

    [Fact]
    public async Task CreatePayPalOrder_EmptyCart_ReturnsFailure()
    {
        var (sp, _) = BuildServiceProvider(nameof(CreatePayPalOrder_EmptyCart_ReturnsFailure));

        using var scope = sp.CreateScope();
        var handler = new CreatePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        var result = await handler.Handle(
            new CreatePayPalOrderCommand(Student1, "student@test.com"),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("empty", result.Errors.First(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CapturePayPalOrder_ValidOrder_MarksOrderPaidAndGrantsEnrollments()
    {
        var (sp, _) = BuildServiceProvider(nameof(CapturePayPalOrder_ValidOrder_MarksOrderPaidAndGrantsEnrollments));
        await SeedCourse(sp, Course1, "3D Course", 1000m);
        await SeedCart(sp, Student1, Course1, 1000m);

        using var scope = sp.CreateScope();
        var createHandler = new CreatePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        var createResult = await createHandler.Handle(
            new CreatePayPalOrderCommand(Student1, "student@test.com"),
            CancellationToken.None);

        Assert.True(createResult.Succeeded);

        // Capture payment
        var captureHandler = new CapturePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        var captureResult = await captureHandler.Handle(
            new CapturePayPalOrderCommand("PAYPAL-ORDER-123", createResult.OrderId),
            CancellationToken.None);

        Assert.True(captureResult.Succeeded);
        Assert.Equal("CAPTURE-456", captureResult.CaptureId);

        // Verify Order & Payment status
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var order = await paymentsDb.Orders.Include(o => o.Payments).FirstOrDefaultAsync(o => o.Id == createResult.OrderId!.Value);
        Assert.NotNull(order);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.NotNull(order.PaidAt);

        var payment = order.Payments.First();
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);

        // Verify Enrollment is granted
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var enrollment = await learningDb.Enrollments.FirstOrDefaultAsync(e => e.StudentId == Student1 && e.CourseId == Course1);
        Assert.NotNull(enrollment);
        Assert.Equal(Domain.Payments.EnrollmentSource.Purchase, enrollment.Source);

        // Verify catalog count incremented
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var course = await catalogDb.Courses.FindAsync(Course1);
        Assert.NotNull(course);
        Assert.Equal(1, course.EnrolledStudentsCount);
    }

    [Fact]
    public async Task CapturePayPalOrder_AlreadyPaid_IsIdempotent()
    {
        var (sp, _) = BuildServiceProvider(nameof(CapturePayPalOrder_AlreadyPaid_IsIdempotent));
        await SeedCourse(sp, Course1, "3D Course", 1000m);
        await SeedCart(sp, Student1, Course1, 1000m);

        using var scope = sp.CreateScope();
        var createHandler = new CreatePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        var createResult = await createHandler.Handle(
            new CreatePayPalOrderCommand(Student1, "student@test.com"),
            CancellationToken.None);

        var captureHandler = new CapturePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        // First capture
        var firstCapture = await captureHandler.Handle(
            new CapturePayPalOrderCommand("PAYPAL-ORDER-123", createResult.OrderId),
            CancellationToken.None);
        Assert.True(firstCapture.Succeeded);

        // Second capture (idempotent duplicate call)
        var secondCapture = await captureHandler.Handle(
            new CapturePayPalOrderCommand("PAYPAL-ORDER-123", createResult.OrderId),
            CancellationToken.None);
        Assert.True(secondCapture.Succeeded);
        Assert.Contains("already captured", secondCapture.Message, StringComparison.OrdinalIgnoreCase);

        // Ensure enrollment is not duplicated
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var enrollments = await learningDb.Enrollments.Where(e => e.StudentId == Student1 && e.CourseId == Course1).ToListAsync();
        Assert.Single(enrollments);
    }

    [Fact]
    public async Task CapturePayPalOrder_PayPalApiFails_MarksOrderFailed()
    {
        var (sp, fakePayPal) = BuildServiceProvider(nameof(CapturePayPalOrder_PayPalApiFails_MarksOrderFailed));
        await SeedCourse(sp, Course1, "3D Course", 1000m);
        await SeedCart(sp, Student1, Course1, 1000m);

        using var scope = sp.CreateScope();
        var createHandler = new CreatePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        var createResult = await createHandler.Handle(
            new CreatePayPalOrderCommand(Student1, "student@test.com"),
            CancellationToken.None);

        // Configure PayPal to fail on capture
        fakePayPal.ShouldFailCapture = true;

        var captureHandler = new CapturePayPalOrderCommandHandler(
            scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>(),
            scope.ServiceProvider.GetRequiredService<ILearningDbContext>(),
            scope.ServiceProvider.GetRequiredService<ICatalogDbContext>(),
            scope.ServiceProvider.GetRequiredService<IPayPalService>());

        var captureResult = await captureHandler.Handle(
            new CapturePayPalOrderCommand("PAYPAL-ORDER-123", createResult.OrderId),
            CancellationToken.None);

        Assert.False(captureResult.Succeeded);

        // Order and payment should be Failed
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var order = await paymentsDb.Orders.Include(o => o.Payments).FirstOrDefaultAsync(o => o.Id == createResult.OrderId!.Value);
        Assert.NotNull(order);
        Assert.Equal(OrderStatus.Failed, order.Status);
        Assert.Equal(PaymentStatus.Failed, order.Payments.First().Status);

        // No enrollments granted
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var enrollment = await learningDb.Enrollments.FirstOrDefaultAsync(e => e.StudentId == Student1 && e.CourseId == Course1);
        Assert.Null(enrollment);
    }

    [Fact]
    public async Task PayPalGateway_MissingWebhookId_ShouldFailClosed()
    {
        var settings = Microsoft.Extensions.Options.Options.Create(new PayPalSettings
        {
            ClientId = "test-client",
            ClientSecret = "test-secret",
            WebhookId = "" // Empty — must fail closed
        });
        var logger = Microsoft.Extensions.Logging.Abstractions.NullLogger<Infrastructure.Payments.PayPalPaymentGateway>.Instance;
        var gateway = new Infrastructure.Payments.PayPalPaymentGateway(new HttpClient(), settings, logger);

        var result = await gateway.VerifyWebhookSignatureAsync("{}", new Dictionary<string, string>());
        Assert.False(result);
    }
}
