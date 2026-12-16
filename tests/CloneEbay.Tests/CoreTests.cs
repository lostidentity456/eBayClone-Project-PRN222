using CloneEbay.Data.Entities;
using CloneEbay.Services.Common;
using CloneEbay.Services.Interaction;
using CloneEbay.Services.Orders;
using CloneEbay.Services.Payments;
using Microsoft.Extensions.Options;

namespace CloneEbay.Tests;

public class PricingTests
{
    private static readonly DateTime Now = new(2026, 6, 1, 12, 0, 0);
    private static PricedLine Line(int productId, int sellerId, decimal price, int qty = 1) =>
        new(productId, "P" + productId, "", sellerId, "S" + sellerId, qty, price, 10);

    [Theory]
    [InlineData("Ha Noi", "Vietnam", 2.00)]
    [InlineData("Ho Chi Minh", "Vietnam", 2.00)]
    [InlineData("Nha Trang", "Vietnam", 3.50)]
    [InlineData("Bangkok", "Thailand", 8.00)]
    [InlineData("Paris", "France", 15.00)]
    public void ShippingFee_depends_on_zone(string city, string country, decimal expected) =>
        Assert.Equal(expected, Pricing.ShippingFee(new Address { City = city, Country = country }, 50m));

    [Fact]
    public void Shipping_is_free_from_100() =>
        Assert.Equal(0m, Pricing.ShippingFee(new Address { City = "Paris", Country = "France" }, 100m));

    [Fact]
    public void Calculate_splits_orders_by_seller_and_applies_coupon()
    {
        var coupon = new Coupon { Code = "TEN", DiscountPercent = 10, SellerId = 1, StartDate = Now.AddDays(-1), EndDate = Now.AddDays(1) };
        var groups = Pricing.Calculate([Line(1, 1, 30m, 2), Line(2, 2, 20m)], new Address { City = "Ha Noi" }, coupon, Now);

        Assert.Equal(2, groups.Count);
        var g1 = groups.Single(g => g.SellerId == 1);
        Assert.Equal(60m, g1.Subtotal);
        Assert.Equal(6m, g1.Discount);
        Assert.Equal(2m, g1.ShippingFee);
        Assert.Equal(56m, g1.Total);
        var g2 = groups.Single(g => g.SellerId == 2);
        Assert.Equal(0m, g2.Discount); // coupon is only for seller 1
        Assert.Equal(22m, g2.Total);
    }

    [Fact]
    public void Expired_or_used_up_coupon_gives_no_discount()
    {
        var lines = new[] { Line(1, 1, 50m) };
        var expired = new Coupon { DiscountPercent = 20, StartDate = Now.AddDays(-10), EndDate = Now.AddDays(-1) };
        var usedUp = new Coupon { DiscountPercent = 20, MaxUsage = 5, UsedCount = 5 };
        Assert.Equal(0m, Pricing.Discount(expired, lines, Now));
        Assert.Equal(0m, Pricing.Discount(usedUp, lines, Now));
    }

    [Fact]
    public void Product_coupon_only_discounts_that_product()
    {
        var c = new Coupon { DiscountPercent = 50, ProductId = 2 };
        Assert.Equal(10m, Pricing.Discount(c, [Line(1, 1, 100m), Line(2, 1, 20m)], Now));
    }
}

public class SecurityTests
{
    [Fact]
    public void Password_hash_verifies_and_is_salted()
    {
        var a = PasswordHasher.Hash("Secret123");
        var b = PasswordHasher.Hash("Secret123");
        Assert.NotEqual(a, b);
        Assert.True(PasswordHasher.Verify("Secret123", a));
        Assert.False(PasswordHasher.Verify("secret123", a));
        Assert.False(PasswordHasher.Verify("x", null));
    }

    [Fact]
    public void Payment_token_round_trips_and_detects_tampering()
    {
        var gw = new PayPalSimulatorGateway(Options.Create(new PaymentOptions { SecretKey = "test-key" }));
        var token = gw.CreateToken(new PaymentStartRequest(7, [1, 2], 99.50m));
        var data = gw.ReadToken(token);
        Assert.NotNull(data);
        Assert.Equal(7, data!.UserId);
        Assert.Equal([1, 2], data.OrderIds);
        Assert.Equal(99.50m, data.Amount);

        var tampered = "x" + token[1..];
        Assert.Null(gw.ReadToken(tampered));

        var other = new PayPalSimulatorGateway(Options.Create(new PaymentOptions { SecretKey = "other-key" }));
        Assert.Null(other.ReadToken(token));
    }

    [Fact]
    public void Reputation_score_uses_positive_rate_and_average()
    {
        Assert.Equal(0, ReviewService.ReputationScore(null));
        Assert.Equal(100, ReviewService.ReputationScore(new Feedback { TotalReviews = 3, PositiveRate = 100, AverageRating = 5 }));
        Assert.Equal(53, ReviewService.ReputationScore(new Feedback { TotalReviews = 3, PositiveRate = 50, AverageRating = 3 }));
    }
}
