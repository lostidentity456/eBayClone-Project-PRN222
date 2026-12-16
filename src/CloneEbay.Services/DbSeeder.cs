using CloneEbay.Data;
using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Interaction;
using Microsoft.EntityFrameworkCore;

namespace CloneEbay.Services;

/// <summary>
/// Demo data. It runs only when the User table is empty.
/// Demo accounts (password for all: Demo@123):
///   admin@cloneebay.local (super admin), monitor@cloneebay.local, support@cloneebay.local,
///   seller1@cloneebay.local, seller2@cloneebay.local, buyer1@cloneebay.local, buyer2@cloneebay.local
/// </summary>
public static class DbSeeder
{
    public const string DemoPassword = "Demo@123";

    public static async Task SeedAsync(CloneEbayDbContext db)
    {
        if (await db.Users.AnyAsync()) return;
        var rnd = new Random(42);
        var now = DateTime.Now;
        var hash = PasswordHasher.Hash(DemoPassword);

        User NewUser(string name, string email, string role, string? adminLevel = null, string seller = SellerStatuses.None, int daysAgo = 200) => new()
        {
            Username = name, Email = email, Password = hash, Role = role, AdminLevel = adminLevel, SellerStatus = seller,
            IsEmailVerified = true, CreatedAt = now.AddDays(-daysAgo), AvatarUrl = null,
        };

        var admin = NewUser("Admin", "admin@cloneebay.local", Roles.Admin, AdminLevels.Super, daysAgo: 400);
        var monitor = NewUser("Monitor", "monitor@cloneebay.local", Roles.Admin, AdminLevels.Monitor, daysAgo: 390);
        var support = NewUser("Support", "support@cloneebay.local", Roles.Admin, AdminLevels.Support, daysAgo: 390);
        var s1 = NewUser("techzone", "seller1@cloneebay.local", Roles.Seller, seller: SellerStatuses.Approved, daysAgo: 350);
        var s2 = NewUser("vintagehub", "seller2@cloneebay.local", Roles.Seller, seller: SellerStatuses.Approved, daysAgo: 300);
        // A new seller (20 days old): selling limits, money on hold until delivery.
        var s3 = NewUser("starter.shop", "seller3@cloneebay.local", Roles.Seller, seller: SellerStatuses.Approved, daysAgo: 20);
        var b1 = NewUser("an.nguyen", "buyer1@cloneebay.local", Roles.Buyer, daysAgo: 250);
        var b2 = NewUser("binh.tran", "buyer2@cloneebay.local", Roles.Buyer, daysAgo: 20);
        var users = new List<User> { admin, monitor, support, s1, s2, s3, b1, b2 };
        // Some extra buyers spread over the year, for the "new users" chart.
        for (var i = 1; i <= 25; i++)
            users.Add(NewUser($"user{i:00}", $"user{i:00}@cloneebay.local", Roles.Buyer, daysAgo: rnd.Next(0, 360)));
        db.Users.AddRange(users);
        await db.SaveChangesAsync();

        db.Stores.AddRange(
            new Store { SellerId = s1.Id, ReturnDays = 60, ReturnShippingPaidBy = "seller", StoreName = "TechZone", Description = "New and refurbished electronics with a 1-year warranty.",
                BannerImageUrl = "https://picsum.photos/seed/techzone/1200/250" },
            new Store { SellerId = s2.Id, AcceptsReturns = false, StoreName = "Vintage Hub", Description = "Collectibles, vintage fashion and home decor.",
                BannerImageUrl = "https://picsum.photos/seed/vintagehub/1200/250" },
            new Store { SellerId = s3.Id, StoreName = "Starter Shop", Description = "Handmade phone cases and small gifts. New on CloneEbay!",
                BannerImageUrl = "https://picsum.photos/seed/startershop/1200/250" });

        var addr1 = new Address { UserId = b1.Id, FullName = "Nguyen Van An", Phone = "0901234567", Street = "12 Ly Thuong Kiet",
            City = "Ha Noi", State = "Hoan Kiem", Country = "Vietnam", IsDefault = true };
        var addr2 = new Address { UserId = b1.Id, FullName = "Nguyen Van An", Phone = "0901234567", Street = "45 Tran Phu",
            City = "Nha Trang", State = "Khanh Hoa", Country = "Vietnam", IsDefault = false };
        var addr3 = new Address { UserId = b2.Id, FullName = "Tran Thi Binh", Phone = "0912345678", Street = "88 Nguyen Hue",
            City = "Ho Chi Minh", State = "District 1", Country = "Vietnam", IsDefault = true };
        db.Addresses.AddRange(addr1, addr2, addr3);

        var cats = new[] { "Electronics", "Fashion", "Home & Garden", "Collectibles & Art", "Sporting Goods", "Toys & Hobbies", "Books", "Motors Parts" }
            .Select(n => new Category { Name = n }).ToList();
        db.Categories.AddRange(cats);
        await db.SaveChangesAsync();

        (string Title, int Cat, decimal Price, string Cond)[] techItems =
        [
            ("Wireless Noise Cancelling Headphones", 0, 89.99m, "New"),
            ("Mechanical Keyboard RGB, Brown Switches", 0, 54.50m, "New"),
            ("27-inch 4K IPS Monitor", 0, 249.00m, "New"),
            ("Refurbished Smartphone 128GB Unlocked", 0, 199.00m, "Refurbished"),
            ("USB-C Fast Charger 65W", 0, 19.99m, "New"),
            ("Portable SSD 1TB", 0, 79.00m, "New"),
            ("Action Camera 4K Waterproof", 0, 120.00m, "Used"),
            ("Smart Watch Fitness Tracker", 0, 45.00m, "New"),
            ("Bluetooth Speaker Mini", 0, 25.00m, "New"),
            ("Gaming Mouse 16000 DPI", 0, 29.90m, "New"),
            ("Running Shoes Lightweight", 4, 59.00m, "New"),
            ("Yoga Mat Non-slip 6mm", 4, 18.50m, "New"),
            ("Camping Tent for 2 People", 4, 75.00m, "Used"),
            ("Drone with HD Camera", 5, 139.00m, "New"),
            ("Car Phone Holder Magnetic", 7, 9.99m, "New"),
            ("LED Headlight Bulbs H4 (pair)", 7, 22.00m, "New"),
            ("Programming in C# - Complete Guide", 6, 35.00m, "Used"),
            ("Electric Kettle 1.7L Stainless", 2, 27.00m, "New"),
        ];
        (string Title, int Cat, decimal Price, string Cond)[] vintageItems =
        [
            ("Vintage Leather Jacket Brown, Size M", 1, 85.00m, "Used"),
            ("Retro Film Camera 35mm", 3, 110.00m, "Used"),
            ("Handmade Ceramic Vase", 2, 32.00m, "New"),
            ("Vinyl Record Collection (10 LPs)", 3, 95.00m, "Used"),
            ("Silk Scarf Floral Pattern", 1, 21.00m, "New"),
            ("Antique Brass Pocket Watch", 3, 150.00m, "Used"),
            ("Wooden Chess Set Hand-carved", 5, 64.00m, "New"),
            ("Classic Novel Box Set (5 books)", 6, 40.00m, "Used"),
            ("Denim Jeans Straight Fit", 1, 29.00m, "New"),
            ("Rattan Wall Mirror", 2, 48.00m, "New"),
            ("Vintage Postcards Set (50 pcs)", 3, 15.00m, "Used"),
            ("Canvas Tote Bag", 1, 12.00m, "New"),
            ("Model Train Starter Set", 5, 89.00m, "Used"),
            ("Indoor Plant Pot Set (3 pcs)", 2, 24.00m, "New"),
        ];

        var products = new List<Product>();
        void Add(User seller, (string Title, int Cat, decimal Price, string Cond) x, int idx)
        {
            var seed = x.Title.Replace(' ', '-').ToLowerInvariant()[..Math.Min(20, x.Title.Length)];
            products.Add(new Product
            {
                Title = x.Title, Price = x.Price, CategoryId = cats[x.Cat].Id, SellerId = seller.Id, Condition = x.Cond,
                Description = $"{x.Title}.\n\nCondition: {x.Cond}. Ships within 1 business day. 30-day returns accepted.\n" +
                              "Please contact us with the chat button if you have a question.",
                Images = $"https://picsum.photos/seed/{seed}/800/600\nhttps://picsum.photos/seed/{seed}-2/800/600\nhttps://picsum.photos/seed/{seed}-3/800/600",
                IsAuction = false, Status = ProductStatuses.Active, CreatedAt = now.AddDays(-rnd.Next(1, 300)).AddMinutes(-idx),
                Inventory = new Inventory { Quantity = rnd.Next(0, 10) == 0 ? 2 : rnd.Next(5, 60), LastUpdated = now },
            });
        }
        for (var i = 0; i < techItems.Length; i++) Add(s1, techItems[i], i);
        for (var i = 0; i < vintageItems.Length; i++) Add(s2, vintageItems[i], i);
        // seller3 (new): 7 items worth $330 of the 10 items / $500 limit.
        foreach (var (title, cat, price, qty) in new[] { ("Handmade Leather Phone Case", 0, 25m, 3), ("Knitted Wool Scarf", 1, 40m, 2), ("Scented Soy Candle Set", 2, 87.5m, 2) })
            products.Add(new Product
            {
                Title = title, Price = price, CategoryId = cats[cat].Id, SellerId = s3.Id, Condition = "New", IsAuction = false,
                Description = $"{title}. Handmade in Da Nang. Ships within 2 business days.", Status = ProductStatuses.Active,
                Images = $"https://picsum.photos/seed/{title.Replace(' ', '-').ToLowerInvariant()}/800/600",
                CreatedAt = now.AddDays(-10), Inventory = new Inventory { Quantity = qty, LastUpdated = now },
            });

        // Auctions
        var auction1 = new Product
        {
            Title = "Rare Collectible Coin 1890 (Auction)", Price = 50m, CategoryId = cats[3].Id, SellerId = s2.Id, Condition = "Used",
            Description = "Silver coin in very good condition. Highest bid wins. Has a reserve price.", IsAuction = true, AuctionEndTime = now.AddDays(3),
            ReservePrice = 80m,
            Images = "https://picsum.photos/seed/coin1890/800/600", Status = ProductStatuses.Active, CreatedAt = now.AddDays(-2),
            Inventory = new Inventory { Quantity = 1, LastUpdated = now },
        };
        var auction2 = new Product
        {
            Title = "Gaming Laptop RTX (Auction)", Price = 400m, CategoryId = cats[0].Id, SellerId = s1.Id, Condition = "Used",
            Description = "Lightly used gaming laptop. Starts at $400.", IsAuction = true, AuctionEndTime = now.AddHours(20),
            Images = "https://picsum.photos/seed/laptoprtx/800/600", Status = ProductStatuses.Active, CreatedAt = now.AddDays(-1),
            Inventory = new Inventory { Quantity = 1, LastUpdated = now },
        };
        var auction3 = new Product
        {
            Title = "Vintage Film Camera 1975 (Auction)", Price = 120m, CategoryId = cats[3].Id, SellerId = s2.Id, Condition = "Used",
            Description = "Working film camera with a 50 mm lens. Bid, or use Buy it now before the first bid.", IsAuction = true,
            AuctionEndTime = now.AddDays(5), BuyItNowPrice = 180m,
            Images = "https://picsum.photos/seed/filmcam75/800/600", Status = ProductStatuses.Active, CreatedAt = now.AddHours(-5),
            Inventory = new Inventory { Quantity = 1, LastUpdated = now },
        };
        products.Add(auction1);
        products.Add(auction2);
        products.Add(auction3);
        db.Products.AddRange(products);
        await db.SaveChangesAsync();

        // Proxy bids, as the bidding rules make them (see ProxyBidding):
        // coin: buyer1 max $58, then buyer2 max $70 -> buyer2 leads at $59, reserve ($80) not met.
        // laptop: buyer2 max $450 -> buyer2 leads at the start price $400.
        db.ProxyBids.AddRange(
            new ProxyBid { ProductId = auction1.Id, BidderId = b1.Id, MaxAmount = 58m, PlacedAt = now.AddHours(-30) },
            new ProxyBid { ProductId = auction1.Id, BidderId = b2.Id, MaxAmount = 70m, PlacedAt = now.AddHours(-10) },
            new ProxyBid { ProductId = auction2.Id, BidderId = b2.Id, MaxAmount = 450m, PlacedAt = now.AddHours(-3) });
        db.Bids.AddRange(
            new Bid { ProductId = auction1.Id, BidderId = b1.Id, Amount = 50m, BidTime = now.AddHours(-30) },
            new Bid { ProductId = auction1.Id, BidderId = b1.Id, Amount = 58m, BidTime = now.AddHours(-10), IsAutomatic = true },
            new Bid { ProductId = auction1.Id, BidderId = b2.Id, Amount = 59m, BidTime = now.AddHours(-10) },
            new Bid { ProductId = auction2.Id, BidderId = b2.Id, Amount = 400m, BidTime = now.AddHours(-3) });

        db.Coupons.AddRange(
            new Coupon { Code = "WELCOME10", DiscountPercent = 10, StartDate = now.AddDays(-30), EndDate = now.AddDays(180), MaxUsage = 1000 },
            new Coupon { Code = "TECH15", DiscountPercent = 15, StartDate = now.AddDays(-5), EndDate = now.AddDays(60), MaxUsage = 100, SellerId = s1.Id },
            new Coupon { Code = "VASE20", DiscountPercent = 20, StartDate = now.AddDays(-5), EndDate = now.AddDays(30), MaxUsage = 20,
                SellerId = s2.Id, ProductId = products.First(p => p.Title!.StartsWith("Handmade Ceramic")).Id });

        // Past orders over the last year (for reports and reviews).
        var buyers = new[] { (b1, addr1), (b2, addr3) };
        var statuses = new[] { OrderStatuses.Delivered, OrderStatuses.Delivered, OrderStatuses.Delivered, OrderStatuses.Shipped,
            OrderStatuses.Confirmed, OrderStatuses.Processing, OrderStatuses.Cancelled };
        var normal = products.Where(p => p.IsAuction != true && p.SellerId != s3.Id).ToList();
        var orders = new List<OrderTable>();
        for (var i = 0; i < 70; i++)
        {
            var (buyer, address) = buyers[rnd.Next(buyers.Length)];
            var p = normal[rnd.Next(normal.Count)];
            var qty = rnd.Next(1, 3);
            // The last 10 orders are recent and have every status, so the seller and admin pages have work to show.
            var recent = i >= 60;
            var date = recent ? now.AddDays(-rnd.Next(0, 6)).AddHours(-rnd.Next(1, 20)) : now.AddDays(-rnd.Next(7, 360)).AddHours(-rnd.Next(0, 24));
            var status = recent ? statuses[i % statuses.Length]
                : rnd.Next(10) == 0 ? OrderStatuses.Cancelled : OrderStatuses.Delivered;
            var subtotal = p.Price!.Value * qty;
            var fee = Orders.Pricing.ShippingFee(address, subtotal);
            var method = rnd.Next(2) == 0 ? PaymentMethods.PayPal : PaymentMethods.Cod;
            var paid = status is OrderStatuses.Delivered || (method == PaymentMethods.PayPal && status != OrderStatuses.Cancelled);
            var o = new OrderTable
            {
                BuyerId = buyer.Id, SellerId = p.SellerId, AddressId = address.Id, OrderDate = date, Status = status,
                Subtotal = subtotal, ShippingFee = fee, TotalPrice = subtotal + fee,
                Items = [new OrderItem { ProductId = p.Id, Quantity = qty, UnitPrice = p.Price }],
                Payments = [new Payment { UserId = buyer.Id, Amount = subtotal + fee, Method = method,
                    Status = status == OrderStatuses.Cancelled ? PaymentStatuses.Cancelled : paid ? PaymentStatuses.Completed : PaymentStatuses.Pending,
                    PaidAt = paid ? date.AddMinutes(5) : null, TransactionId = paid ? "PAYID-SEED" + i.ToString("0000") : null }],
            };
            if (status == OrderStatuses.Delivered) o.DeliveredAt = date.AddDays(3);
            if (status is OrderStatuses.Shipped or OrderStatuses.Delivered)
                o.Shipments.Add(new ShippingInfo { Carrier = "CE Express (simulated)", TrackingNumber = $"CE{date:yyMMdd}{100000 + i}VN",
                    Status = status == OrderStatuses.Delivered ? "Delivered" : "InTransit", EstimatedArrival = date.AddDays(3) });
            orders.Add(o);
        }
        db.Orders.AddRange(orders);
        await db.SaveChangesAsync();

        // Reviews for some delivered items.
        string[] good = ["Great product, fast shipping!", "Exactly as described. Thank you.", "Very good quality for the price.", "Works perfectly."];
        string[] bad = ["Shipping was slow.", "The item has a small scratch.", "Not as good as I hoped."];
        var reviewed = new HashSet<(int, int)>();
        foreach (var o in orders.Where(o => o.Status == OrderStatuses.Delivered))
        {
            var item = o.Items[0];
            if (rnd.Next(3) == 0 || !reviewed.Add((o.BuyerId!.Value, item.ProductId!.Value))) continue;
            var rating = rnd.Next(10) < 8 ? rnd.Next(4, 6) : rnd.Next(2, 4);
            db.Reviews.Add(new Review
            {
                ProductId = item.ProductId, ReviewerId = o.BuyerId, Rating = rating,
                Comment = rating >= 4 ? good[rnd.Next(good.Length)] : bad[rnd.Next(bad.Length)],
                CreatedAt = o.OrderDate!.Value.AddDays(5),
                SellerReply = rating < 4 ? "Sorry about that. Please message us and we will help." : null,
            });
        }

        db.Messages.AddRange(
            new Message { SenderId = b1.Id, ReceiverId = s1.Id, Content = "Hi, does the headphone come with a case?", Timestamp = now.AddHours(-5), IsRead = true },
            new Message { SenderId = s1.Id, ReceiverId = b1.Id, Content = "Yes, a hard case and a USB-C cable are included.", Timestamp = now.AddHours(-4) });

        await SeedCasesAsync(db, orders, b1, b2, now);
        db.SystemFeedbacks.Add(new SystemFeedback { UserId = b2.Id, Subject = "Search suggestion",
            Content = "Please add a filter for free shipping.", CreatedAt = now.AddDays(-2) });
        db.Notifications.Add(new Notification { UserId = b1.Id, Title = "Welcome to CloneEbay",
            Content = "Use the code WELCOME10 to get 10% off.", Link = "/Products", Type = "promo", CreatedAt = now });
        await db.SaveChangesAsync();

        // Transaction feedback (eBay style). Old orders: most buyers rated the seller, and sellers rated buyers.
        // The newest delivered orders have no feedback yet, so the demo shows "leave feedback".
        string[] positive = ["Fast shipping and exactly as described. A+ seller!", "Great communication. Would buy again.",
            "Item arrived well packed. Thank you!", "Smooth transaction, recommended."];
        string[] neutral = ["Item OK, but shipping took longer than expected.", "Fine, but the box was a bit damaged."];
        string[] negative = ["Item not as described. The color is different.", "The seller did not answer my messages."];
        var rated = orders.Where(o => o.Status is OrderStatuses.Delivered or OrderStatuses.Shipped).ToList();
        foreach (var o in rated)
        {
            var index = orders.IndexOf(o);
            var created = o.OrderDate!.Value.AddDays(5);
            if (created > now) created = now.AddHours(-1);
            if (index >= 60 && index != 63) continue;     // recent orders: waiting for feedback
            var roll = rnd.Next(100);
            var rating = index == 63 ? FeedbackRatings.Negative
                : roll < 86 ? FeedbackRatings.Positive : roll < 94 ? FeedbackRatings.Neutral : FeedbackRatings.Negative;
            if (index == 63) created = now.AddDays(-1);
            int Stars(int good) => rating == FeedbackRatings.Positive ? rnd.Next(4, 6) : rnd.Next(good, 4);
            db.TransactionFeedbacks.Add(new TransactionFeedback
            {
                OrderId = o.Id, FromUserId = o.BuyerId!.Value, ToUserId = o.SellerId!.Value, Role = FeedbackRoles.Buyer,
                Rating = rating, CreatedAt = created,
                Comment = rating switch
                {
                    FeedbackRatings.Positive => positive[rnd.Next(positive.Length)],
                    FeedbackRatings.Neutral => neutral[rnd.Next(neutral.Length)],
                    _ => negative[rnd.Next(negative.Length)],
                },
                ItemAsDescribed = Stars(1), Communication = Stars(2), ShippingTime = Stars(2),
                ShippingCharges = o.ShippingFee == 0 ? 5 : Stars(3),
                Reply = rating == FeedbackRatings.Negative && index != 63 ? "We are sorry. We sent a refund for the difference." : null,
                RepliedAt = rating == FeedbackRatings.Negative && index != 63 ? created.AddDays(1) : null,
            });
            if (index < 60 && rnd.Next(4) != 0)
                db.TransactionFeedbacks.Add(new TransactionFeedback
                {
                    OrderId = o.Id, FromUserId = o.SellerId!.Value, ToUserId = o.BuyerId!.Value, Role = FeedbackRoles.Seller,
                    Rating = FeedbackRatings.Positive, Comment = "Quick payment. Great buyer, thank you!", CreatedAt = created.AddHours(3),
                });
        }
        await db.SaveChangesAsync();
        await Feedbacks.FeedbackService.RecalculateSellerAsync(db, s1.Id, now);
        await Feedbacks.FeedbackService.RecalculateSellerAsync(db, s2.Id, now);

        // Seller finances: build the ledger from the orders, then weekly payouts in the past 8 weeks.
        // seller2 pays out weekly (on Tuesday), seller1 daily.
        var fees = new Finance.FeeOptions();
        foreach (var s in new[] { s1, s2 })
        {
            await Finance.FinanceService.SyncSellerCoreAsync(db, fees, s.Id, now);
            for (var k = 8; k >= 1; k--)
                await Finance.FinanceService.PayoutCoreAsync(db, fees, s.Id, now, "scheduled", now.Date.AddDays(-7 * k).AddHours(6));
        }
        (await db.Stores.FirstAsync(x => x.SellerId == s2.Id)).PayoutSchedule = "weekly";
        await db.SaveChangesAsync();
    }

    /// <summary>Demo returns and cases. Policy: TechZone (seller1) 60-day free returns; Vintage Hub (seller2) no returns.</summary>
    private static async Task SeedCasesAsync(CloneEbayDbContext db, List<OrderTable> orders, User b1, User b2, DateTime now)
    {
        // Recent delivered orders, so that the return time is still open.
        var recent = orders.Where(o => o.Status == OrderStatuses.Delivered).OrderByDescending(o => o.OrderDate).ToList();
        foreach (var o in recent.Take(4)) { o.OrderDate = now.AddDays(-8); o.DeliveredAt = now.AddDays(-5); }

        // 1. "Damaged" return, the seller did not answer in 3 business days: the buyer can ask CloneEbay to step in.
        var o1 = recent[0];
        db.ReturnRequests.Add(new ReturnRequest
        {
            OrderId = o1.Id, UserId = o1.BuyerId, ReasonCode = ReturnReasons.Damaged, IsNotAsDescribed = true,
            Reason = "The box was broken and the item has a scratch.", ReturnShippingPaidBy = "seller",
            Status = ReturnStatuses.Requested, CreatedAt = now.AddDays(-4), SellerDeadline = now.AddDays(-1),
        });
        // 2. Return accepted, the buyer must send the item back.
        var o2 = recent[1];
        db.ReturnRequests.Add(new ReturnRequest
        {
            OrderId = o2.Id, UserId = o2.BuyerId, ReasonCode = ReturnReasons.ChangedMind, Reason = "I ordered the wrong size.",
            ReturnShippingPaidBy = "buyer", Status = ReturnStatuses.WaitingShipment, CreatedAt = now.AddDays(-2),
            SellerDeadline = now.AddDays(1), SellerNote = "OK, please send it back in the original box.", BuyerShipBy = now.AddDays(5),
        });
        // 3. An "item not received" case that the buyer escalated: waiting for an admin decision.
        var shipped = orders.FirstOrDefault(o => o.Status == OrderStatuses.Shipped);
        if (shipped != null)
        {
            shipped.OrderDate = now.AddDays(-14);
            foreach (var s in shipped.Shipments) s.EstimatedArrival = now.AddDays(-9);
            db.Disputes.Add(new Dispute
            {
                OrderId = shipped.Id, RaisedBy = shipped.BuyerId, Reason = "Item not received", Status = CaseStatuses.Escalated,
                Description = "The tracking has not changed for a week.", CreatedAt = now.AddDays(-8),
                SellerDeadline = now.AddDays(-5), EscalatedAt = now.AddDays(-1),
                SellerResponse = "I sent it on time. Please wait a few more days.", Resolution = "Buyer asked for help: still nothing.",
            });
        }
        // 4. A closed return with a partial refund (history).
        var o4 = recent[2];
        var refund = Math.Round((o4.TotalPrice ?? 0) * 0.2m, 2);
        if (o4.Payments.Any(p => p.Status == PaymentStatuses.Completed))
        {
            o4.RefundedAmount = refund;
            o4.Payments.Add(new Payment { UserId = o4.BuyerId, Amount = -refund, Method = o4.Payments[0].Method,
                Status = PaymentStatuses.Refunded, PaidAt = now.AddDays(-3), TransactionId = "RFND-SEED0001" });
        }
        db.ReturnRequests.Add(new ReturnRequest
        {
            OrderId = o4.Id, UserId = o4.BuyerId, ReasonCode = ReturnReasons.NotAsDescribed, IsNotAsDescribed = true,
            Reason = "The color is a bit different from the photo.", ReturnShippingPaidBy = "seller", Status = ReturnStatuses.Closed,
            CreatedAt = now.AddDays(-4), SellerDeadline = now.AddDays(-1), PartialRefundOffer = refund, RefundAmount = refund,
            Outcome = CaseOutcomes.PartialRefund, ClosedAt = now.AddDays(-3), SellerNote = "Sorry. Keep it, and here is 20% back.",
        });
        await Task.CompletedTask;
    }
}
