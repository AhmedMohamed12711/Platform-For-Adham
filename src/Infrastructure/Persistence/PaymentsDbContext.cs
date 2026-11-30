using Application.Common.Interfaces;
using Domain.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Infrastructure.Persistence;

public class PaymentsDbContext(DbContextOptions<PaymentsDbContext> options)
    : DbContext(options), IPaymentsDbContext
{
    public new DatabaseFacade Database => base.Database;
    public DbSet<Cart> Carts => Set<Cart>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Coupon> Coupons => Set<Coupon>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Cart>(b =>
        {
            b.ToTable("Carts");
            b.HasKey(x => x.Id);
            b.HasIndex(x => x.StudentId).IsUnique();
        });

        builder.Entity<CartItem>(b =>
        {
            b.ToTable("CartItems");
            b.HasKey(x => x.Id);
            b.HasIndex(x => new { x.CartId, x.CourseId }).IsUnique();
            b.Property(x => x.Price).HasPrecision(18, 2);
            b.Property(x => x.DiscountPrice).HasPrecision(18, 2);
            b.HasOne(x => x.Cart).WithMany(x => x.Items).HasForeignKey(x => x.CartId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Order>(b =>
        {
            b.ToTable("Orders");
            b.HasKey(x => x.Id);
            b.Property(x => x.TotalBeforeDiscount).HasPrecision(18, 2);
            b.Property(x => x.TotalAfterCoupon).HasPrecision(18, 2);
            b.Property(x => x.CouponDiscountAmount).HasPrecision(18, 2);
            b.HasIndex(x => x.StudentId);
            b.HasIndex(x => new { x.Status, x.CreatedAt });
        });

        builder.Entity<OrderItem>(b =>
        {
            b.ToTable("OrderItems");
            b.HasKey(x => x.Id);
            b.Property(x => x.UnitPrice).HasPrecision(18, 2);
            b.HasOne(x => x.Order).WithMany(x => x.Items).HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Payment>(b =>
        {
            b.ToTable("Payments");
            b.HasKey(x => x.Id);
            b.Property(x => x.Amount).HasPrecision(18, 2);
            b.Property(x => x.GatewayEventId).HasMaxLength(128);
            // Unique index on GatewayEventId - filtered to ignore NULLs (not all payments have webhook events)
            b.HasIndex(x => x.GatewayEventId).IsUnique().HasFilter("[GatewayEventId] IS NOT NULL");
            b.HasIndex(x => x.IdempotencyKey).IsUnique().HasFilter("[IdempotencyKey] IS NOT NULL");
            b.HasIndex(x => new { x.GatewayRef, x.Gateway });
            b.HasOne(x => x.Order).WithMany(x => x.Payments).HasForeignKey(x => x.OrderId);
        });

        builder.Entity<Coupon>(b =>
        {
            b.ToTable("Coupons");
            b.HasKey(x => x.Id);
            b.Property(x => x.Code).HasMaxLength(50).IsRequired();
            b.HasIndex(x => x.Code).IsUnique();
            b.Property(x => x.Value).HasPrecision(18, 2);
            b.Property(x => x.RowVersion).IsRowVersion();
        });
    }
}
