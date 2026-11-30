using Application.Payments.Commands.AddToCart;
using Application.Payments.Commands.CartActions;
using Application.Payments.Commands.Checkout;
using Application.Payments.Commands.Coupons;
using Application.Payments.Commands.Enrollments;
using Application.Payments.Commands.Webhook;
using Application.Payments.Queries;
using Application.Common.Interfaces;
using Domain.Catalog;
using Domain.Payments;
using Infrastructure.BackgroundJobs;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Tests;

public class PaymentsTests
{
    private static readonly Guid Student1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid Student2 = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static readonly Guid Course1  = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Course2  = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private ServiceProvider BuildServiceProvider(string dbName)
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
        services.AddScoped<IPaymentGateway, Infrastructure.Payments.MockPaymentGateway>();
        return services.BuildServiceProvider();
    }

    /// <summary>Seed Published courses in Catalog so AddToCart can load server-side prices.</summary>
    private static async Task SeedCatalogCourses(IServiceProvider sp, params (Guid Id, string Title, string Slug, decimal Price, decimal? DiscountPrice)[] courses)
    {
        using var scope = sp.CreateScope();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        foreach (var c in courses)
        {
            var exists = await catalogDb.Courses.AnyAsync(x => x.Id == c.Id);
            if (!exists)
            {
                catalogDb.Courses.Add(new Course
                {
                    Id = c.Id,
                    Title = c.Title,
                    Slug = c.Slug,
                    Subtitle = "Test",
                    Description = "Test",
                    InstructorId = Guid.NewGuid(),
                    InstructorName = "Adham Architect",
                    Price = c.Price,
                    DiscountPrice = c.DiscountPrice,
                    Status = CourseStatus.Published,
                    CategoryId = Guid.NewGuid()
                });
            }
        }
        await catalogDb.SaveChangesAsync();
    }

    /// <summary>
    /// Helper — creates a fresh scope per AddToCart call to isolate the Change Tracker.
    /// Now uses the new 2-param AddToCartCommand (prices loaded server-side from Catalog).
    /// </summary>
    private static async Task AddCourseToCart(IServiceProvider sp, Guid studentId, Guid courseId)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        await new AddToCartCommandHandler(db, learningDb, catalogDb)
            .Handle(new AddToCartCommand(studentId, courseId), CancellationToken.None);
    }

    // ─── Test 1: Add Items to Cart ────────────────────────────────────────────

    [Fact]
    public async Task AddToCart_ShouldCreateCartAndAddItems_Idempotent()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        await SeedCatalogCourses(sp,
            (Course1, "3ds Max Basics", "3ds-max-basics", 199.99m, 149.99m),
            (Course2, "Corona Renderer Pro", "corona-renderer-pro", 299.99m, null));

        await AddCourseToCart(sp, Student1, Course1);
        await AddCourseToCart(sp, Student1, Course2);

        // Idempotent: duplicate add should be ignored
        await AddCourseToCart(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var cart = await db.Carts.Include(c => c.Items).AsNoTracking()
            .FirstOrDefaultAsync(c => c.StudentId == Student1);

        Assert.NotNull(cart);
        Assert.Equal(2, cart.Items.Count);
    }

    // ─── Test 2: Remove from Cart ─────────────────────────────────────────────

    [Fact]
    public async Task RemoveFromCart_ShouldRemoveItemSuccessfully()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        await SeedCatalogCourses(sp,
            (Course1, "3ds Max Basics", "3ds-max-basics", 199.99m, null));

        await AddCourseToCart(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();

        var removed = await new RemoveFromCartCommandHandler(db).Handle(
            new RemoveFromCartCommand(Student1, Course1), CancellationToken.None);

        Assert.True(removed);

        var cart = await db.Carts.Include(c => c.Items).AsNoTracking()
            .FirstOrDefaultAsync(c => c.StudentId == Student1);
        Assert.Empty(cart!.Items);
    }

    // ─── Test 3: Apply Coupon (Percentage) ───────────────────────────────────

    [Fact]
    public async Task ApplyCoupon_Percentage_ShouldCalculateDiscount()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            db.Coupons.Add(new Coupon { Code = "SAVE20", DiscountType = DiscountType.Percentage, Value = 20, IsActive = true });
            await db.SaveChangesAsync();
        }

        await SeedCatalogCourses(sp,
            (Course1, "Test Course", "test-course", 100m, null));

        await AddCourseToCart(sp, Student1, Course1);

        using var applyScope = sp.CreateScope();
        var applyDb = applyScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var result = await new ApplyCouponCommandHandler(applyDb).Handle(
            new ApplyCouponCommand(Student1, "SAVE20"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(20m, result.DiscountAmount);
    }

    // ─── Test 4: Apply Expired Coupon ────────────────────────────────────────

    [Fact]
    public async Task ApplyCoupon_Expired_ShouldReturnError()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            db.Coupons.Add(new Coupon
            {
                Code = "EXPIRED", DiscountType = DiscountType.Fixed, Value = 50,
                ExpiryDate = DateTime.UtcNow.AddDays(-1), IsActive = true
            });
            await db.SaveChangesAsync();
        }

        await SeedCatalogCourses(sp,
            (Course1, "Test Course", "test-course", 100m, null));

        await AddCourseToCart(sp, Student1, Course1);

        using var couponScope = sp.CreateScope();
        var couponDb = couponScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var result = await new ApplyCouponCommandHandler(couponDb).Handle(
            new ApplyCouponCommand(Student1, "EXPIRED"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Errors);
    }

    // ─── Test 5: Full Checkout Flow (Gateway-Based) ────────────────────────────

    [Fact]
    public async Task Checkout_ShouldCreatePendingInstaPayOrder()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        await SeedCatalogCourses(sp,
            (Course1, "3ds Max Basics", "3ds-max-basics", 199.99m, 149.99m),
            (Course2, "Corona Renderer Pro", "corona-renderer-pro", 299.99m, null));

        await AddCourseToCart(sp, Student1, Course1);
        await AddCourseToCart(sp, Student1, Course2);

        using var scope = sp.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var result = await new CheckoutOrderCommandHandler(paymentsDb, learningDb, catalogDb).Handle(
            new CheckoutOrderCommand(Student1, "student@test.com"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.NotNull(result.OrderId);

        var order = await paymentsDb.Orders.Include(o => o.Items).AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == result.OrderId);

        Assert.NotNull(order);
        Assert.Equal(OrderStatus.Pending, order.Status); // Pending until webhook confirms
        Assert.Equal(2, order.Items.Count);

        // Enrollments NOT granted yet (pending payment)
        var enrollments = await learningDb.Enrollments.AsNoTracking()
            .Where(e => e.StudentId == Student1).ToListAsync();
        Assert.Empty(enrollments);

        // Payment record created
        var payment = await paymentsDb.Payments.AsNoTracking()
            .FirstOrDefaultAsync(p => p.OrderId == order.Id);
        Assert.NotNull(payment);
        Assert.Equal(PaymentStatus.Pending, payment.Status);

        var cart = await paymentsDb.Carts.Include(c => c.Items).AsNoTracking()
            .FirstOrDefaultAsync(c => c.StudentId == Student1);
        Assert.Empty(cart!.Items);
    }

    // ─── Test 6: Checkout With Coupon ─────────────────────────────────────────

    [Fact]
    public async Task Checkout_WithCoupon_ShouldApplyDiscountToOrder()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            db.Coupons.Add(new Coupon { Code = "ARCH10", DiscountType = DiscountType.Percentage, Value = 10, IsActive = true });
            await db.SaveChangesAsync();
        }

        await SeedCatalogCourses(sp,
            (Course1, "Test Course", "test-course", 200m, null));

        await AddCourseToCart(sp, Student1, Course1);

        using (var couponScope = sp.CreateScope())
        {
            var db = couponScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            await new ApplyCouponCommandHandler(db).Handle(
                new ApplyCouponCommand(Student1, "ARCH10"), CancellationToken.None);
        }

        using var checkoutScope = sp.CreateScope();
        var paymentsDb = checkoutScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = checkoutScope.ServiceProvider.GetRequiredService<ILearningDbContext>();

        var catalogDb = checkoutScope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var result = await new CheckoutOrderCommandHandler(paymentsDb, learningDb, catalogDb).Handle(
            new CheckoutOrderCommand(Student1, "student@test.com"), CancellationToken.None);

        Assert.True(result.Succeeded);

        var order = await paymentsDb.Orders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == result.OrderId!.Value);
        Assert.NotNull(order);
        Assert.Equal(200m, order.TotalBeforeDiscount);
        Assert.Equal(180m, order.TotalAfterCoupon);
        Assert.Equal(20m, order.CouponDiscountAmount);
        Assert.Equal("ARCH10", order.CouponCode);

        var refreshedCoupon = await paymentsDb.Coupons.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Code == "ARCH10");
        Assert.Equal(1, refreshedCoupon!.UsedCount);
    }

    // ─── Test 7: Cannot Add Already Enrolled Course to Cart ──────────────────

    [Fact]
    public async Task AddToCart_AlreadyEnrolled_ShouldThrow()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        await SeedCatalogCourses(sp,
            (Course1, "3ds Max Basics", "3ds-max-basics", 199.99m, null));

        // Grant enrollment first
        using (var grantScope = sp.CreateScope())
        {
            var grantLearningDb = grantScope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            await new AdminGrantEnrollmentCommandHandler(grantLearningDb).Handle(
                new AdminGrantEnrollmentCommand(Student1, Course1, "3ds Max Basics", "3ds-max-basics", null),
                CancellationToken.None);
        }

        // Try to add to cart — should throw
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AddCourseToCart(sp, Student1, Course1));
    }

    // ─── Test 8: Admin Coupon CRUD ────────────────────────────────────────────

    [Fact]
    public async Task AdminCoupon_CreateToggleDelete_ShouldWork()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();

        var coupon = await new CreateCouponCommandHandler(db).Handle(
            new CreateCouponCommand("SUMMER30", DiscountType.Percentage, 30, null, 100),
            CancellationToken.None);

        Assert.Equal("SUMMER30", coupon.Code);
        Assert.True(coupon.IsActive);

        var toggled = await new ToggleCouponCommandHandler(db).Handle(
            new ToggleCouponCommand(coupon.Id, false), CancellationToken.None);
        Assert.True(toggled);

        var dbCoupon = await db.Coupons.FindAsync(coupon.Id);
        Assert.False(dbCoupon!.IsActive);

        var deleted = await new DeleteCouponCommandHandler(db).Handle(
            new DeleteCouponCommand(coupon.Id), CancellationToken.None);
        Assert.True(deleted);

        Assert.Null(await db.Coupons.FindAsync(coupon.Id));
    }

    // ─── Test 9: GetMyCart Query ──────────────────────────────────────────────

    [Fact]
    public async Task GetMyCart_ShouldReturnCartWithCorrectTotals()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        await SeedCatalogCourses(sp,
            (Course1, "Course A", "course-a", 100m, null),
            (Course2, "Course B", "course-b", 250m, 200m));

        await AddCourseToCart(sp, Student1, Course1);
        await AddCourseToCart(sp, Student1, Course2);

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var cart = await new GetMyCartQueryHandler(db).Handle(
            new GetMyCartQuery(Student1), CancellationToken.None);

        Assert.NotNull(cart);
        Assert.Equal(2, cart.Items.Count);
        Assert.Equal(300m, cart.SubTotal); // 100 + 200 (effective)
        Assert.Equal(0m, cart.DiscountAmount);
        Assert.Equal(300m, cart.Total);
    }

    // ─── Test 10: Admin Grant & Revoke Enrollment ────────────────────────────

    [Fact]
    public async Task AdminGrantRevoke_Enrollment_ShouldWork()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();

        var enrollmentId = await new AdminGrantEnrollmentCommandHandler(learningDb).Handle(
            new AdminGrantEnrollmentCommand(Student2, Course1, "3ds Max Basics", "3ds-max-basics", null),
            CancellationToken.None);
        Assert.NotEqual(Guid.Empty, enrollmentId);

        var isEnrolledHandler = new IsEnrolledQueryHandler(learningDb);

        var isEnrolled = await isEnrolledHandler.Handle(
            new IsEnrolledQuery(Student2, Course1), CancellationToken.None);
        Assert.True(isEnrolled);

        var revoked = await new RevokeEnrollmentCommandHandler(learningDb).Handle(
            new RevokeEnrollmentCommand(Student2, Course1), CancellationToken.None);
        Assert.True(revoked);

        var isStillEnrolled = await isEnrolledHandler.Handle(
            new IsEnrolledQuery(Student2, Course1), CancellationToken.None);
        Assert.False(isStillEnrolled);
    }

    // ─── Test 11: Server-Side Pricing — tampered price ignored ───────────────

    [Fact]
    public async Task AddToCart_ServerSidePricing_ShouldUseCatalogPrice()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        // Seed course with price 500
        await SeedCatalogCourses(sp,
            (Course1, "Expensive Course", "expensive", 500m, null));

        // Add to cart — no price in command
        await AddCourseToCart(sp, Student1, Course1);

        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var cart = await db.Carts.Include(c => c.Items).AsNoTracking()
            .FirstOrDefaultAsync(c => c.StudentId == Student1);

        // Price came from Catalog, not the client
        Assert.Equal(500m, cart!.Items.First().Price);
    }

    [Fact]
    public async Task Checkout_ShouldRepriceFromCatalog_WhenCartPriceIsStale()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedCatalogCourses(sp, (Course1, "Dynamic Price Course", "dynamic-price", 100m, null));
        await AddCourseToCart(sp, Student1, Course1);

        using (var scope = sp.CreateScope())
        {
            var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var course = await catalogDb.Courses.FirstAsync(c => c.Id == Course1);
            course.Price = 250m;
            await catalogDb.SaveChangesAsync();
        }

        using var checkoutScope = sp.CreateScope();
        var paymentsDb = checkoutScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = checkoutScope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb2 = checkoutScope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var result = await new CheckoutOrderCommandHandler(paymentsDb, learningDb, catalogDb2).Handle(
            new CheckoutOrderCommand(Student1, "student@test.com"), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(250m, result.TotalAfterCoupon);

        var order = await paymentsDb.Orders.Include(o => o.Items).AsNoTracking()
            .FirstAsync(o => o.Id == result.OrderId);
        Assert.Equal(250m, order.TotalBeforeDiscount);
        Assert.Equal(250m, order.Items.Single().UnitPrice);
    }

    [Fact]
    public async Task Checkout_WithInvalidAppliedCoupon_ShouldReturnError()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedCatalogCourses(sp, (Course1, "Coupon Course", "coupon-course", 200m, null));

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            db.Coupons.Add(new Coupon { Code = "ONCE", DiscountType = DiscountType.Fixed, Value = 50, IsActive = true });
            await db.SaveChangesAsync();
        }

        await AddCourseToCart(sp, Student1, Course1);

        using (var scope = sp.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var applied = await new ApplyCouponCommandHandler(db).Handle(
                new ApplyCouponCommand(Student1, "ONCE"), CancellationToken.None);
            Assert.True(applied.Succeeded);

            var coupon = await db.Coupons.FirstAsync(c => c.Code == "ONCE");
            coupon.IsActive = false;
            await db.SaveChangesAsync();
        }

        using var checkoutScope = sp.CreateScope();
        var paymentsDb = checkoutScope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = checkoutScope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb = checkoutScope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var result = await new CheckoutOrderCommandHandler(paymentsDb, learningDb, catalogDb).Handle(
            new CheckoutOrderCommand(Student1, "student@test.com"), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("inactive", result.Errors[0], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Webhook_InvalidSignature_ShouldRejectWithoutStateChange()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

        var order = new Order
        {
            StudentId = Student1,
            StudentEmail = "student@test.com",
            Status = OrderStatus.Pending,
            TotalBeforeDiscount = 100m,
            TotalAfterCoupon = 100m
        };
        var payment = new Payment
        {
            Order = order,
            Gateway = PaymentGateway.Paymob,
            GatewayRef = "GW-INVALID",
            Amount = 100m,
            Status = PaymentStatus.Pending
        };
        paymentsDb.Orders.Add(order);
        paymentsDb.Payments.Add(payment);
        await paymentsDb.SaveChangesAsync();

        var handler = new ProcessWebhookCommandHandler(
            paymentsDb, learningDb, catalogDb,
            new StaticPaymentGateway(new WebhookVerificationResult(false, order.Id, "GW-INVALID", true, 100m, "{}")));

        var result = await handler.Handle(
            new ProcessWebhookCommand(PaymentGateway.Paymob, "{}", "bad-signature"),
            CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(OrderStatus.Pending, order.Status);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Empty(await learningDb.Enrollments.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Webhook_DuplicatePaidEvent_ShouldGrantEnrollmentOnce()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());
        await SeedCatalogCourses(sp, (Course1, "Webhook Course", "webhook-course", 100m, null));

        using var scope = sp.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

        var order = new Order
        {
            StudentId = Student1,
            StudentEmail = "student@test.com",
            Status = OrderStatus.Pending,
            TotalBeforeDiscount = 100m,
            TotalAfterCoupon = 100m,
            Items =
            {
                new OrderItem
                {
                    CourseId = Course1,
                    CourseTitle = "Webhook Course",
                    CourseSlug = "webhook-course",
                    InstructorName = "Adham",
                    UnitPrice = 100m
                }
            }
        };
        var payment = new Payment
        {
            Order = order,
            Gateway = PaymentGateway.Paymob,
            GatewayRef = "GW-PAID",
            Amount = 100m,
            Status = PaymentStatus.Pending
        };
        paymentsDb.Orders.Add(order);
        paymentsDb.Payments.Add(payment);
        await paymentsDb.SaveChangesAsync();

        var handler = new ProcessWebhookCommandHandler(
            paymentsDb, learningDb, catalogDb,
            new StaticPaymentGateway(new WebhookVerificationResult(true, order.Id, "GW-PAID", true, 100m, "{}")));

        var first = await handler.Handle(new ProcessWebhookCommand(PaymentGateway.Paymob, "{}", "valid"), CancellationToken.None);
        var second = await handler.Handle(new ProcessWebhookCommand(PaymentGateway.Paymob, "{}", "valid"), CancellationToken.None);

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Equal(PaymentStatus.Succeeded, payment.Status);
        Assert.Equal(1, await learningDb.Enrollments.CountAsync(e => e.StudentId == Student1 && e.CourseId == Course1));
    }

    [Fact]
    public async Task PendingOrderExpiryJob_ShouldCancelOldPendingOrdersAndPayments()
    {
        var sp = BuildServiceProvider(Guid.NewGuid().ToString());

        using var scope = sp.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var learningDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
        var progressDb = scope.ServiceProvider.GetRequiredService<ILearningProgressDbContext>();
        var catalogDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
        var identityDb = scope.ServiceProvider.GetRequiredService<IIdentityDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<OrderExpiryJob>>();

        var order = new Order
        {
            StudentId = Student1,
            StudentEmail = "student@test.com",
            Status = OrderStatus.Pending,
            TotalBeforeDiscount = 100m,
            TotalAfterCoupon = 100m,
            CreatedAt = DateTime.UtcNow.AddMinutes(-121),
            Payments =
            {
                new Payment
                {
                    Gateway = PaymentGateway.Paymob,
                    GatewayRef = "GW-OLD",
                    Amount = 100m,
                    Status = PaymentStatus.Pending
                }
            }
        };
        paymentsDb.Orders.Add(order);
        await paymentsDb.SaveChangesAsync();

        var job = new OrderExpiryJob(paymentsDb, logger);

        await job.CancelExpiredPendingOrdersAsync();

        Assert.Equal(OrderStatus.Cancelled, order.Status);
        Assert.Equal(PaymentStatus.Cancelled, order.Payments.Single().Status);
        Assert.NotNull(order.Payments.Single().ProcessedAt);
    }

    [Fact]
    public async Task CancelExpiredPendingOrders_WithCoupon_ShouldDecrementCouponUsedCount()
    {
        var sp = BuildServiceProvider(nameof(CancelExpiredPendingOrders_WithCoupon_ShouldDecrementCouponUsedCount));
        using var scope = sp.CreateScope();
        var paymentsDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
        var logger = scope.ServiceProvider.GetRequiredService<ILogger<OrderExpiryJob>>();

        var coupon = new Coupon
        {
            Id = Guid.NewGuid(),
            Code = "EXPIRYTEST50",
            DiscountType = DiscountType.Percentage,
            Value = 50m,
            UsedCount = 5,
            MaxUses = 10,
            ExpiryDate = DateTime.UtcNow.AddDays(7)
        };
        paymentsDb.Coupons.Add(coupon);

        var order = new Order
        {
            StudentId = Student1,
            StudentEmail = "student@test.com",
            Status = OrderStatus.Pending,
            TotalBeforeDiscount = 100m,
            TotalAfterCoupon = 50m,
            CouponId = coupon.Id,
            CreatedAt = DateTime.UtcNow.AddMinutes(-125),
            Payments =
            {
                new Payment
                {
                    Gateway = PaymentGateway.Paymob,
                    GatewayRef = "GW-OLD-COUPON",
                    Amount = 50m,
                    Status = PaymentStatus.Pending
                }
            }
        };
        paymentsDb.Orders.Add(order);
        await paymentsDb.SaveChangesAsync();

        var job = new OrderExpiryJob(paymentsDb, logger);
        await job.CancelExpiredPendingOrdersAsync();

        var updatedCoupon = await paymentsDb.Coupons.FindAsync(coupon.Id);
        Assert.NotNull(updatedCoupon);
        Assert.Equal(4, updatedCoupon.UsedCount);

        var updatedOrder = await paymentsDb.Orders.FindAsync(order.Id);
        Assert.NotNull(updatedOrder);
        Assert.Equal(OrderStatus.Cancelled, updatedOrder.Status);
    }

    [Fact]
    public async Task RefundOrder_ShouldRevokeEnrollment_AndDecrementCatalogEnrolledCount()
    {
        var sp = BuildServiceProvider(nameof(RefundOrder_ShouldRevokeEnrollment_AndDecrementCatalogEnrolledCount));
        await SeedCatalogCourses(sp, (Course1, "Unreal Engine ArchViz", "unreal-archviz", 1200m, null));

        var orderId = Guid.NewGuid();

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            // Setup enrolled count = 1
            var course = await cDb.Courses.FirstAsync(c => c.Id == Course1);
            course.EnrolledStudentsCount = 1;

            // Setup paid order
            var order = new Order
            {
                Id = orderId,
                StudentId = Student1,
                Status = OrderStatus.Paid,
                TotalBeforeDiscount = 1200,
                TotalAfterCoupon = 1200
            };
            order.Items.Add(new OrderItem { CourseId = Course1, CourseTitle = "Unreal Engine ArchViz", UnitPrice = 1200 });
            order.Payments.Add(new Payment
            {
                Gateway = PaymentGateway.InstaPay,
                Amount = 1200,
                Status = PaymentStatus.Succeeded,
                GatewayRef = "MOCK-REFUND-1"
            });
            pDb.Orders.Add(order);

            // Setup enrollment
            lDb.Enrollments.Add(new Domain.Learning.Enrollment
            {
                StudentId = Student1,
                CourseId = Course1,
                CourseTitle = "Unreal Engine ArchViz",
                OrderId = orderId
            });

            await pDb.SaveChangesAsync();
            await lDb.SaveChangesAsync();
            await cDb.SaveChangesAsync();
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();
            var handler = new Application.Payments.Commands.Refund.RefundOrderCommandHandler(pDb, lDb, cDb);
            var result = await handler.Handle(new Application.Payments.Commands.Refund.RefundOrderCommand(orderId, "Customer request"), CancellationToken.None);

            Assert.True(result.Succeeded);
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            var order = await pDb.Orders.FirstAsync(o => o.Id == orderId);
            Assert.Equal(OrderStatus.Refunded, order.Status);

            var enrollment = await lDb.Enrollments.FirstAsync(e => e.StudentId == Student1 && e.CourseId == Course1);
            Assert.True(enrollment.IsRevoked);

            var course = await cDb.Courses.FirstAsync(c => c.Id == Course1);
            Assert.Equal(0, course.EnrolledStudentsCount);
        }
    }

    private sealed class StaticPaymentGateway(WebhookVerificationResult verificationResult) : IPaymentGateway
    {
        public PaymentGateway GatewayType => PaymentGateway.Paymob;

        public Task<InitiatePaymentResult> InitiatePaymentAsync(
            Guid orderId,
            decimal amount,
            string customerEmail,
            string description,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new InitiatePaymentResult(true, "https://pay.test", "key", verificationResult.GatewayRef, null));

        public Task<WebhookVerificationResult> VerifyWebhookAsync(
            string payload,
            string? signature,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(verificationResult);

        public Task<RefundResult> RefundAsync(
            string gatewayRef,
            decimal amount,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new RefundResult(true, "refund", null));
    }
}
