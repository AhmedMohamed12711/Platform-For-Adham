namespace Domain.Payments;

public enum OrderStatus
{
    Pending = 0,
    Paid = 1,
    Failed = 2,
    Refunded = 3,
    Cancelled = 4
}

public enum PaymentStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
    Refunded = 3,
    Cancelled = 4
}

public enum PaymentGateway
{
    Paymob = 0,
    Fawry = 1,
    Stripe = 2
}

public enum DiscountType
{
    Percentage = 0,
    Fixed = 1
}

public enum EnrollmentSource
{
    Purchase = 0,
    CouponFree = 1,
    AdminGrant = 2
}
