namespace Domain.Payments;

public class Coupon
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = string.Empty;
    public DiscountType DiscountType { get; set; }
    public decimal Value { get; set; }
    public DateTime? ExpiryDate { get; set; }
    public int? MaxUses { get; set; }
    public int UsedCount { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public byte[] RowVersion { get; set; } = [];

    public bool IsValid(DateTime now)
    {
        if (!IsActive) return false;
        if (ExpiryDate.HasValue && now > ExpiryDate.Value) return false;
        if (MaxUses.HasValue && UsedCount >= MaxUses.Value) return false;
        return true;
    }

    public string? GetInvalidReason(DateTime now)
    {
        if (!IsActive) return "Coupon is inactive.";
        if (ExpiryDate.HasValue && now > ExpiryDate.Value) return "Coupon has expired.";
        if (MaxUses.HasValue && UsedCount >= MaxUses.Value) return "Coupon usage limit has been reached.";
        return null;
    }

    public decimal ApplyTo(decimal price)
    {
        if (DiscountType == DiscountType.Percentage)
            return Math.Max(0, price - price * Value / 100m);
        return Math.Max(0, price - Value);
    }
}
