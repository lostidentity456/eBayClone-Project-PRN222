using CloneEbay.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Data;

public class CloneEbayDbContext(DbContextOptions<CloneEbayDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Address> Addresses => Set<Address>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<OrderTable> Orders => Set<OrderTable>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<ShippingInfo> ShippingInfos => Set<ShippingInfo>();
    public DbSet<ReturnRequest> ReturnRequests => Set<ReturnRequest>();
    public DbSet<Bid> Bids => Set<Bid>();
    public DbSet<Review> Reviews => Set<Review>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Coupon> Coupons => Set<Coupon>();
    public DbSet<Inventory> Inventories => Set<Inventory>();
    public DbSet<Feedback> Feedbacks => Set<Feedback>();
    public DbSet<Dispute> Disputes => Set<Dispute>();
    public DbSet<SellerLedgerEntry> Ledger => Set<SellerLedgerEntry>();
    public DbSet<Payout> Payouts => Set<Payout>();
    public DbSet<SellingLimitRequest> LimitRequests => Set<SellingLimitRequest>();
    public DbSet<Store> Stores => Set<Store>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<SystemFeedback> SystemFeedbacks => Set<SystemFeedback>();
    public DbSet<ProxyBid> ProxyBids => Set<ProxyBid>();
    public DbSet<SecondChanceOffer> SecondChanceOffers => Set<SecondChanceOffer>();
    public DbSet<TransactionFeedback> TransactionFeedbacks => Set<TransactionFeedback>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<decimal>().HavePrecision(10, 2);
        b.Properties<decimal?>().HavePrecision(10, 2);
        b.Properties<DateTime>().HaveColumnType("datetime");
        b.Properties<DateTime?>().HaveColumnType("datetime");
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<User>(e =>
        {
            e.ToTable("User");
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.AvatarUrl).HasColumnName("avatarURL");
            e.Property(x => x.SellerStatus).HasDefaultValue(SellerStatuses.None);
        });

        m.Entity<Address>(e =>
        {
            e.ToTable("Address");
            e.HasOne(x => x.User).WithMany(u => u.Addresses).HasForeignKey(x => x.UserId);
        });

        m.Entity<Category>().ToTable("Category");

        m.Entity<Product>(e =>
        {
            e.ToTable("Product");
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId);
            e.HasOne(x => x.Seller).WithMany().HasForeignKey(x => x.SellerId);
            e.HasOne(x => x.Inventory).WithOne(i => i.Product).HasForeignKey<Inventory>(i => i.ProductId);
            e.Property(x => x.Status).HasDefaultValue(ProductStatuses.Active);
            e.HasIndex(x => new { x.Status, x.CategoryId });
            e.HasIndex(x => x.SellerId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.WinnerId);
            e.HasIndex(x => new { x.IsAuction, x.AuctionStatus, x.AuctionEndTime });
        });

        m.Entity<OrderTable>(e =>
        {
            e.ToTable("OrderTable");
            e.HasOne(x => x.Buyer).WithMany().HasForeignKey(x => x.BuyerId);
            e.HasOne(x => x.Seller).WithMany().HasForeignKey(x => x.SellerId);
            e.HasOne(x => x.Address).WithMany().HasForeignKey(x => x.AddressId);
            e.HasIndex(x => x.BuyerId);
            e.HasIndex(x => x.SellerId);
            e.Property(x => x.Source).HasDefaultValue(OrderSources.Cart);
            e.HasIndex(x => new { x.Status, x.PaymentDueAt });
        });

        m.Entity<OrderItem>(e =>
        {
            e.ToTable("OrderItem");
            e.HasOne(x => x.Order).WithMany(o => o.Items).HasForeignKey(x => x.OrderId);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        });

        m.Entity<Payment>(e =>
        {
            e.ToTable("Payment");
            e.HasOne(x => x.Order).WithMany(o => o.Payments).HasForeignKey(x => x.OrderId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
        });

        m.Entity<ShippingInfo>(e =>
        {
            e.ToTable("ShippingInfo");
            e.HasOne(x => x.Order).WithMany(o => o.Shipments).HasForeignKey(x => x.OrderId);
        });

        m.Entity<ReturnRequest>(e =>
        {
            e.ToTable("ReturnRequest");
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId);
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.DecidedBy);
            e.HasIndex(x => new { x.OrderId, x.Status });
        });

        m.Entity<Bid>(e =>
        {
            e.ToTable("Bid");
            e.HasOne(x => x.Product).WithMany(p => p.Bids).HasForeignKey(x => x.ProductId);
            e.HasOne(x => x.Bidder).WithMany().HasForeignKey(x => x.BidderId);
        });

        m.Entity<Review>(e =>
        {
            e.ToTable("Review");
            e.HasOne(x => x.Product).WithMany(p => p.Reviews).HasForeignKey(x => x.ProductId);
            e.HasOne(x => x.Reviewer).WithMany().HasForeignKey(x => x.ReviewerId);
        });

        m.Entity<Message>(e =>
        {
            e.ToTable("Message");
            e.HasOne(x => x.Sender).WithMany().HasForeignKey(x => x.SenderId);
            e.HasOne(x => x.Receiver).WithMany().HasForeignKey(x => x.ReceiverId);
            e.HasIndex(x => new { x.SenderId, x.ReceiverId, x.Timestamp });
        });

        m.Entity<Coupon>(e =>
        {
            e.ToTable("Coupon");
            e.Property(x => x.DiscountPercent).HasPrecision(5, 2);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SellerId);
        });

        m.Entity<Inventory>().ToTable("Inventory");

        m.Entity<Feedback>(e =>
        {
            e.ToTable("Feedback");
            e.Property(x => x.AverageRating).HasPrecision(3, 2);
            e.Property(x => x.PositiveRate).HasPrecision(5, 2);
            e.HasOne(x => x.Seller).WithMany().HasForeignKey(x => x.SellerId);
        });

        m.Entity<Dispute>(e =>
        {
            e.ToTable("Dispute");
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId);
            e.HasOne(x => x.RaisedByUser).WithMany().HasForeignKey(x => x.RaisedBy);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.DecidedBy);
            e.HasIndex(x => new { x.OrderId, x.Status });
        });

        m.Entity<SellerLedgerEntry>(e =>
        {
            e.ToTable("SellerLedger");
            e.Property(x => x.Amount).HasPrecision(10, 2);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SellerId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<Product>().WithMany().HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne(x => x.Payout).WithMany().HasForeignKey(x => x.PayoutId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => x.SourceKey).IsUnique().HasFilter("[sourceKey] IS NOT NULL");
            e.HasIndex(x => new { x.SellerId, x.CreatedAt });
        });
        m.Entity<SellingLimitRequest>(e =>
        {
            e.ToTable("SellingLimitRequest");
            e.Property(x => x.CurrentValue).HasPrecision(12, 2);
            e.Property(x => x.RequestedValue).HasPrecision(12, 2);
            e.Property(x => x.ApprovedValue).HasPrecision(12, 2);
            e.HasOne(x => x.Seller).WithMany().HasForeignKey(x => x.SellerId).OnDelete(DeleteBehavior.NoAction);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.DecidedBy).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.SellerId, x.Status });
        });
        m.Entity<Payout>(e =>
        {
            e.ToTable("Payout");
            e.Property(x => x.Amount).HasPrecision(10, 2);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SellerId).OnDelete(DeleteBehavior.NoAction);
            e.HasIndex(x => new { x.SellerId, x.CreatedAt });
        });
        m.Entity<Store>(e =>
        {
            e.ToTable("Store");
            e.Property(x => x.BannerImageUrl).HasColumnName("bannerImageURL");
            e.HasOne(x => x.Seller).WithOne(u => u.Store).HasForeignKey<Store>(x => x.SellerId);
        });

        m.Entity<Notification>(e =>
        {
            e.ToTable("Notification");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
            e.HasIndex(x => new { x.UserId, x.IsRead });
        });

        m.Entity<CartItem>(e =>
        {
            e.ToTable("CartItem");
            e.HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
            e.HasIndex(x => new { x.UserId, x.ProductId }).IsUnique();
        });

        m.Entity<SystemFeedback>(e =>
        {
            e.ToTable("SystemFeedback");
            e.HasOne(x => x.User).WithMany().HasForeignKey(x => x.UserId);
        });

        m.Entity<ProxyBid>(e =>
        {
            e.ToTable("ProxyBid");
            e.HasOne(x => x.Product).WithMany(p => p.ProxyBids).HasForeignKey(x => x.ProductId);
            e.HasOne(x => x.Bidder).WithMany().HasForeignKey(x => x.BidderId);
            e.HasIndex(x => new { x.ProductId, x.BidderId }).IsUnique();
        });

        m.Entity<SecondChanceOffer>(e =>
        {
            e.ToTable("SecondChanceOffer");
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
            e.HasOne(x => x.Buyer).WithMany().HasForeignKey(x => x.BuyerId);
            e.HasOne<User>().WithMany().HasForeignKey(x => x.SellerId);
            e.HasOne<OrderTable>().WithMany().HasForeignKey(x => x.OrderId);
            e.HasIndex(x => new { x.BuyerId, x.Status });
        });

        m.Entity<TransactionFeedback>(e =>
        {
            e.ToTable("TransactionFeedback");
            e.HasOne(x => x.Order).WithMany().HasForeignKey(x => x.OrderId);
            e.HasOne(x => x.FromUser).WithMany().HasForeignKey(x => x.FromUserId);
            e.HasOne(x => x.ToUser).WithMany().HasForeignKey(x => x.ToUserId);
            // One feedback per order and direction.
            e.HasIndex(x => new { x.OrderId, x.FromUserId }).IsUnique();
            e.HasIndex(x => new { x.ToUserId, x.CreatedAt });
        });

        // The original schema has no cascade deletes: keep that.
        foreach (var fk in m.Model.GetEntityTypes().SelectMany(t => t.GetForeignKeys()))
            fk.DeleteBehavior = DeleteBehavior.NoAction;
    }
}
