using Domain.Payments;

namespace Application.Payments.DTOs;

public record CartItemDto(
    Guid Id,
    Guid CourseId,
    string CourseTitle,
    string CourseSlug,
    string? CourseThumbnailUrl,
    string InstructorName,
    decimal Price,
    decimal? DiscountPrice,
    decimal EffectivePrice
);

public record CartDto(
    Guid Id,
    Guid StudentId,
    Guid? CouponId,
    IReadOnlyList<CartItemDto> Items,
    decimal SubTotal,
    decimal DiscountAmount,
    decimal Total
);

public record OrderSummaryDto(
    Guid Id,
    Guid StudentId,
    OrderStatus Status,
    decimal TotalBeforeDiscount,
    decimal TotalAfterCoupon,
    string? CouponCode,
    decimal CouponDiscountAmount,
    DateTime CreatedAt,
    DateTime? PaidAt,
    IReadOnlyList<OrderItemDto> Items
);

public record OrderItemDto(
    Guid Id,
    Guid CourseId,
    string CourseTitle,
    string CourseSlug,
    string InstructorName,
    decimal UnitPrice
);

public record CouponDto(
    Guid Id,
    string Code,
    DiscountType DiscountType,
    decimal Value,
    DateTime? ExpiryDate,
    int? MaxUses,
    int UsedCount,
    bool IsActive
);

public record CheckoutResultDto(
    Guid OrderId,
    decimal TotalAfterCoupon,
    string Message,
    string? PaymentRedirectUrl
);

public record EnrollmentDto(
    Guid Id,
    Guid StudentId,
    Guid CourseId,
    string CourseTitle,
    string CourseSlug,
    DateTime GrantedAt,
    DateTime? ExpiresAt,
    bool IsActive
);

public record InstaPaySettingsDto(
    string AccountHandle,
    string PhoneNumber,
    string PaymentLink,
    string AccountName,
    string Instructions
);

public record PendingManualPaymentDto(
    Guid OrderId,
    Guid PaymentId,
    Guid StudentId,
    string StudentEmail,
    decimal Amount,
    OrderStatus OrderStatus,
    PaymentStatus PaymentStatus,
    string? ReceiptImageUrl,
    string? SenderDetails,
    DateTime CreatedAt,
    IReadOnlyList<OrderItemDto> Items
);

public record SubmitReceiptResultDto(
    bool Succeeded,
    Guid OrderId,
    string Message,
    IReadOnlyList<string> Errors
);
