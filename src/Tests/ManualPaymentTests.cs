using Application.Common.Interfaces;
using Application.Payments.Commands.ManualPayment;
using Application.Payments.Models;
using Domain.Catalog;
using Domain.Payments;
using Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Tests;

public class ManualPaymentTests
{
    private static readonly Guid Student1 = Guid.Parse("11111111-aaaa-bbbb-cccc-111111111111");
    private static readonly Guid Student2 = Guid.Parse("22222222-aaaa-bbbb-cccc-222222222222");
    private static readonly Guid Course1 = Guid.Parse("33333333-aaaa-bbbb-cccc-333333333333");
    private static readonly Guid Course2 = Guid.Parse("44444444-aaaa-bbbb-cccc-444444444444");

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

        services.Configure<InstaPaySettings>(opt =>
        {
            opt.AccountHandle = "adhamtarek1144@instapay";
            opt.PhoneNumber = "01555707915";
            opt.PaymentLink = "https://ipn.eg/S/adhamtarek1144/instapay/8II4oY";
            opt.AccountName = "Adham Tarek";
        });

        return services.BuildServiceProvider();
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

    [Fact]
    public async Task SubmitReceipt_ValidPendingOrder_SetsPendingVerification()
    {
        var sp = BuildServiceProvider(nameof(SubmitReceipt_ValidPendingOrder_SetsPendingVerification));
        var orderId = Guid.NewGuid();

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            pDb.Orders.Add(new Order
            {
                Id = orderId,
                StudentId = Student1,
                StudentEmail = "student1@example.com",
                Status = OrderStatus.Pending,
                TotalBeforeDiscount = 500,
                TotalAfterCoupon = 500
            });
            await pDb.SaveChangesAsync();
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var handler = new SubmitPaymentReceiptCommandHandler(pDb);

            var result = await handler.Handle(
                new SubmitPaymentReceiptCommand(orderId, Student1, "01555707915", "/uploads/receipts/test.png"),
                CancellationToken.None);

            Assert.True(result.Succeeded);
            Assert.Equal(orderId, result.OrderId);
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var order = await pDb.Orders.Include(o => o.Payments).FirstAsync(o => o.Id == orderId);

            Assert.Equal(OrderStatus.PendingVerification, order.Status);
            Assert.Single(order.Payments);
            var payment = order.Payments.First();
            Assert.Equal(PaymentStatus.PendingVerification, payment.Status);
            Assert.Equal(PaymentGateway.InstaPay, payment.Gateway);
            Assert.Equal("01555707915", payment.SenderDetails);
            Assert.Equal("/uploads/receipts/test.png", payment.ReceiptImageUrl);
        }
    }

    [Fact]
    public async Task SubmitReceipt_WrongStudent_ReturnsUnauthorized()
    {
        var sp = BuildServiceProvider(nameof(SubmitReceipt_WrongStudent_ReturnsUnauthorized));
        var orderId = Guid.NewGuid();

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            pDb.Orders.Add(new Order
            {
                Id = orderId,
                StudentId = Student1,
                Status = OrderStatus.Pending,
                TotalAfterCoupon = 300
            });
            await pDb.SaveChangesAsync();
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var handler = new SubmitPaymentReceiptCommandHandler(pDb);

            // Student2 tries to submit for Student1's order
            var result = await handler.Handle(
                new SubmitPaymentReceiptCommand(orderId, Student2, "01000000000", "/uploads/receipts/fake.png"),
                CancellationToken.None);

            Assert.False(result.Succeeded);
            Assert.Contains("Unauthorized", result.Errors);
        }
    }

    [Fact]
    public async Task SubmitReceipt_AlreadyPaidOrder_Fails()
    {
        var sp = BuildServiceProvider(nameof(SubmitReceipt_AlreadyPaidOrder_Fails));
        var orderId = Guid.NewGuid();

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            pDb.Orders.Add(new Order
            {
                Id = orderId,
                StudentId = Student1,
                Status = OrderStatus.Paid,
                TotalAfterCoupon = 300
            });
            await pDb.SaveChangesAsync();
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var handler = new SubmitPaymentReceiptCommandHandler(pDb);

            var result = await handler.Handle(
                new SubmitPaymentReceiptCommand(orderId, Student1, "01555707915", "/uploads/receipts/test.png"),
                CancellationToken.None);

            Assert.False(result.Succeeded);
            Assert.Contains("Order already paid.", result.Errors);
        }
    }

    [Fact]
    public async Task ApproveManualPayment_ValidPendingVerification_GrantsEnrollmentsAndClearsCart()
    {
        var sp = BuildServiceProvider(nameof(ApproveManualPayment_ValidPendingVerification_GrantsEnrollmentsAndClearsCart));
        await SeedCourse(sp, Course1, "3ds Max ArchViz", 1000);
        await SeedCourse(sp, Course2, "Corona Rendering", 800);

        var orderId = Guid.NewGuid();

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();

            // Setup student cart
            var cart = new Cart { StudentId = Student1 };
            cart.Items.Add(new CartItem { CourseId = Course1, CourseTitle = "3ds Max ArchViz", Price = 1000 });
            cart.Items.Add(new CartItem { CourseId = Course2, CourseTitle = "Corona Rendering", Price = 800 });
            pDb.Carts.Add(cart);

            // Setup order awaiting verification
            var order = new Order
            {
                Id = orderId,
                StudentId = Student1,
                StudentEmail = "student@example.com",
                Status = OrderStatus.PendingVerification,
                TotalBeforeDiscount = 1800,
                TotalAfterCoupon = 1800
            };
            order.Items.Add(new OrderItem { CourseId = Course1, CourseTitle = "3ds Max ArchViz", CourseSlug = "3ds-max-archviz", UnitPrice = 1000 });
            order.Items.Add(new OrderItem { CourseId = Course2, CourseTitle = "Corona Rendering", CourseSlug = "corona-rendering", UnitPrice = 800 });
            order.Payments.Add(new Payment
            {
                Gateway = PaymentGateway.InstaPay,
                Amount = 1800,
                Status = PaymentStatus.PendingVerification,
                SenderDetails = "01555707915",
                ReceiptImageUrl = "/uploads/receipts/proof.png"
            });
            pDb.Orders.Add(order);

            await pDb.SaveChangesAsync();
        }

        // Admin approves payment
        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            var handler = new ApproveManualPaymentCommandHandler(pDb, lDb, cDb);
            var result = await handler.Handle(new ApproveManualPaymentCommand(orderId, "admin@threedplatform.com"), CancellationToken.None);

            Assert.True(result.Succeeded);
        }

        // Assert Order, Payment, Enrollments, Catalog count, and Cart
        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            var order = await pDb.Orders.Include(o => o.Payments).FirstAsync(o => o.Id == orderId);
            Assert.Equal(OrderStatus.Paid, order.Status);
            Assert.NotNull(order.PaidAt);

            var payment = order.Payments.First();
            Assert.Equal(PaymentStatus.Succeeded, payment.Status);
            Assert.Equal("admin@threedplatform.com", payment.VerifiedBy);
            Assert.NotNull(payment.VerifiedAt);

            // Student enrolled in both courses
            var enrollments = await lDb.Enrollments.Where(e => e.StudentId == Student1).ToListAsync();
            Assert.Equal(2, enrollments.Count);
            Assert.Contains(enrollments, e => e.CourseId == Course1);
            Assert.Contains(enrollments, e => e.CourseId == Course2);

            // Enrolled counts incremented
            var course1 = await cDb.Courses.FirstAsync(c => c.Id == Course1);
            var course2 = await cDb.Courses.FirstAsync(c => c.Id == Course2);
            Assert.Equal(1, course1.EnrolledStudentsCount);
            Assert.Equal(1, course2.EnrolledStudentsCount);

            // Cart cleared
            var cart = await pDb.Carts.Include(c => c.Items).FirstAsync(c => c.StudentId == Student1);
            Assert.Empty(cart.Items);
        }
    }

    [Fact]
    public async Task ApproveManualPayment_IdempotentOnRepeatedCalls()
    {
        var sp = BuildServiceProvider(nameof(ApproveManualPayment_IdempotentOnRepeatedCalls));
        await SeedCourse(sp, Course1, "Photoshop ArchViz", 400);

        var orderId = Guid.NewGuid();

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var order = new Order
            {
                Id = orderId,
                StudentId = Student1,
                Status = OrderStatus.Paid,
                TotalAfterCoupon = 400
            };
            pDb.Orders.Add(order);
            await pDb.SaveChangesAsync();
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var lDb = scope.ServiceProvider.GetRequiredService<ILearningDbContext>();
            var cDb = scope.ServiceProvider.GetRequiredService<ICatalogDbContext>();

            var handler = new ApproveManualPaymentCommandHandler(pDb, lDb, cDb);
            var result = await handler.Handle(new ApproveManualPaymentCommand(orderId, "admin@platform.com"), CancellationToken.None);

            Assert.True(result.Succeeded);
            Assert.Contains("already approved and paid", result.Message);
        }
    }

    [Fact]
    public async Task RejectManualPayment_SetsFailedAndNotes()
    {
        var sp = BuildServiceProvider(nameof(RejectManualPayment_SetsFailedAndNotes));
        var orderId = Guid.NewGuid();

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var order = new Order
            {
                Id = orderId,
                StudentId = Student1,
                Status = OrderStatus.PendingVerification,
                TotalAfterCoupon = 500
            };
            order.Payments.Add(new Payment
            {
                Gateway = PaymentGateway.InstaPay,
                Amount = 500,
                Status = PaymentStatus.PendingVerification
            });
            pDb.Orders.Add(order);
            await pDb.SaveChangesAsync();
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var handler = new RejectManualPaymentCommandHandler(pDb);

            var result = await handler.Handle(
                new RejectManualPaymentCommand(orderId, "Screenshot is blurred and unreadable", "admin@platform.com"),
                CancellationToken.None);

            Assert.True(result.Succeeded);
            Assert.Contains("rejected", result.Message);
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var order = await pDb.Orders.Include(o => o.Payments).FirstAsync(o => o.Id == orderId);

            Assert.Equal(OrderStatus.Failed, order.Status);
            var payment = order.Payments.First();
            Assert.Equal(PaymentStatus.Failed, payment.Status);
            Assert.Equal("Screenshot is blurred and unreadable", payment.AdminNotes);
            Assert.Equal("admin@platform.com", payment.VerifiedBy);
        }
    }

    [Fact]
    public async Task GetPendingManualPayments_ReturnsOnlyPendingVerification()
    {
        var sp = BuildServiceProvider(nameof(GetPendingManualPayments_ReturnsOnlyPendingVerification));

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();

            // 1 Paid
            pDb.Orders.Add(new Order { Id = Guid.NewGuid(), StudentId = Student1, Status = OrderStatus.Paid });
            // 1 Pending (no receipt yet)
            pDb.Orders.Add(new Order { Id = Guid.NewGuid(), StudentId = Student1, Status = OrderStatus.Pending });
            // 1 PendingVerification (with receipt)
            var pendingVerif = new Order
            {
                Id = Guid.NewGuid(),
                StudentId = Student2,
                StudentEmail = "student2@example.com",
                Status = OrderStatus.PendingVerification,
                TotalAfterCoupon = 750
            };
            pendingVerif.Items.Add(new OrderItem { CourseId = Course1, CourseTitle = "Course A", UnitPrice = 750 });
            pendingVerif.Payments.Add(new Payment
            {
                Gateway = PaymentGateway.InstaPay,
                Amount = 750,
                Status = PaymentStatus.PendingVerification,
                SenderDetails = "01555707915",
                ReceiptImageUrl = "/uploads/receipts/proof1.png"
            });
            pDb.Orders.Add(pendingVerif);

            await pDb.SaveChangesAsync();
        }

        using (var scope = sp.CreateScope())
        {
            var pDb = scope.ServiceProvider.GetRequiredService<IPaymentsDbContext>();
            var handler = new GetPendingManualPaymentsQueryHandler(pDb);

            var list = await handler.Handle(new GetPendingManualPaymentsQuery(), CancellationToken.None);

            Assert.Single(list);
            var item = list.First();
            Assert.Equal(Student2, item.StudentId);
            Assert.Equal(750, item.Amount);
            Assert.Equal("01555707915", item.SenderDetails);
            Assert.Equal("/uploads/receipts/proof1.png", item.ReceiptImageUrl);
            Assert.Single(item.Items);
        }
    }

    [Fact]
    public async Task GetPaymentInstructions_ReturnsInstaPaySettings()
    {
        var sp = BuildServiceProvider(nameof(GetPaymentInstructions_ReturnsInstaPaySettings));

        using var scope = sp.CreateScope();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<InstaPaySettings>>();
        var handler = new GetPaymentInstructionsQueryHandler(options);

        var result = await handler.Handle(new GetPaymentInstructionsQuery(), CancellationToken.None);

        Assert.Equal("adhamtarek1144@instapay", result.AccountHandle);
        Assert.Equal("01555707915", result.PhoneNumber);
        Assert.Equal("https://ipn.eg/S/adhamtarek1144/instapay/8II4oY", result.PaymentLink);
        Assert.Equal("Adham Tarek", result.AccountName);
        Assert.False(string.IsNullOrEmpty(result.Instructions));
    }
}
