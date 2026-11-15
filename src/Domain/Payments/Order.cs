namespace Domain.Payments;

public class Order
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid StudentId { get; set; }
    public Guid UserId { get => StudentId; set => StudentId = value; }
    public string StudentEmail { get; set; } = string.Empty;

    public OrderStatus Status { get; set; } = OrderStatus.Pending;
    public decimal TotalBeforeDiscount { get; set; }
    public decimal TotalAfterCoupon { get; set; }

    public Guid? CouponId { get; set; }
    public string? CouponCode { get; set; }
    public decimal CouponDiscountAmount { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? PaidAt { get; set; }

    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();
    public ICollection<Payment> Payments { get; set; } = new List<Payment>();
}

public class OrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Order Order { get; set; } = null!;

    public Guid CourseId { get; set; }
    public string CourseTitle { get; set; } = string.Empty;
    public string CourseSlug { get; set; } = string.Empty;
    public string InstructorName { get; set; } = string.Empty;
    public decimal UnitPrice { get; set; }
}

public class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Order Order { get; set; } = null!;

    public PaymentGateway Gateway { get; set; }
    public string? GatewayRef { get; set; }

    /// <summary>
    /// Unique event ID sent by the payment gateway (e.g. PayPal webhook event ID).
    /// Used for idempotent webhook processing - duplicate events are ignored.
    /// Max 128 chars. Has a filtered unique index (WHERE GatewayEventId IS NOT NULL).
    /// </summary>
    public string? GatewayEventId { get; set; }

    public decimal Amount { get; set; }
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public string? WebhookPayload { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ProcessedAt { get; set; }
    public string? IdempotencyKey { get; set; }
    public string? ReceiptImageUrl { get; set; }
    public string? SenderDetails { get; set; }
    public string? AdminNotes { get; set; }
    public DateTime? VerifiedAt { get; set; }
    public string? VerifiedBy { get; set; }
}
