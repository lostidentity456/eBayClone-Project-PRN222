using CloneEbay.Data.Entities;
using CloneEbay.Services.Cases;

namespace CloneEbay.Tests;

public class CaseRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 15, 10, 0, 0); // Tuesday

    private static OrderTable Delivered(decimal total = 100m, decimal refunded = 0) => new()
    {
        Id = 1, Status = OrderStatuses.Delivered, TotalPrice = total, RefundedAmount = refunded,
        OrderDate = Now.AddDays(-10), DeliveredAt = Now.AddDays(-7),
    };

    [Fact]
    public void BusinessDays_skip_the_weekend()
    {
        var friday = new DateTime(2026, 12, 18, 9, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 23, 9, 0, 0), CaseRules.AddBusinessDays(friday, 3)); // Mon, Tue, Wed
        Assert.Equal(new DateTime(2026, 12, 18, 10, 0, 0), CaseRules.AddBusinessDays(Now, 3));    // Wed, Thu, Fri
    }

    [Fact]
    public void ChangedMind_needs_the_seller_policy()
    {
        var o = Delivered();
        var noReturns = new ReturnPolicy(false, 30, "buyer");
        Assert.NotNull(CaseRules.CanOpenReturn(o, noReturns, ReturnReasons.ChangedMind, o.DeliveredAt!.Value, Now, 30));
        Assert.Null(CaseRules.CanOpenReturn(o, ReturnPolicy.Default, ReturnReasons.ChangedMind, o.DeliveredAt!.Value, Now, 30));
    }

    [Fact]
    public void NotAsDescribed_is_always_covered_by_the_guarantee()
    {
        var o = Delivered();
        var noReturns = new ReturnPolicy(false, 30, "buyer");
        Assert.Null(CaseRules.CanOpenReturn(o, noReturns, ReturnReasons.Damaged, o.DeliveredAt!.Value, Now, 30));
        Assert.Equal("seller", CaseRules.ReturnShippingPayer(ReturnReasons.Damaged, noReturns));
        Assert.Equal("buyer", CaseRules.ReturnShippingPayer(ReturnReasons.ChangedMind, ReturnPolicy.Default));
        Assert.Equal("seller", CaseRules.ReturnShippingPayer(ReturnReasons.ChangedMind, new ReturnPolicy(true, 30, "seller")));
    }

    [Theory]
    [InlineData(29, 30, true)]
    [InlineData(31, 30, false)]
    [InlineData(45, 60, true)]
    public void Return_time_starts_at_delivery(int daysSinceDelivery, int policyDays, bool allowed)
    {
        var o = Delivered();
        var received = Now.AddDays(-daysSinceDelivery);
        var error = CaseRules.CanOpenReturn(o, new ReturnPolicy(true, policyDays, "buyer"), ReturnReasons.ChangedMind, received, Now, 30);
        Assert.Equal(allowed, error == null);
    }

    [Fact]
    public void Longer_seller_policy_also_extends_the_guarantee()
    {
        var o = Delivered();
        var received = Now.AddDays(-45);
        Assert.NotNull(CaseRules.CanOpenReturn(o, ReturnPolicy.Default, ReturnReasons.Defective, received, Now, 30));
        Assert.Null(CaseRules.CanOpenReturn(o, new ReturnPolicy(true, 60, "buyer"), ReturnReasons.Defective, received, Now, 30));
    }

    [Fact]
    public void Return_needs_delivery_and_money_left()
    {
        var shipped = Delivered(); shipped.Status = OrderStatuses.Shipped;
        Assert.NotNull(CaseRules.CanOpenReturn(shipped, ReturnPolicy.Default, ReturnReasons.Damaged, Now, Now, 30));
        Assert.NotNull(CaseRules.CanOpenReturn(Delivered(100, 100), ReturnPolicy.Default, ReturnReasons.Damaged, Now, Now, 30));
        Assert.Equal(60m, CaseRules.Refundable(Delivered(100, 40)));
    }

    [Fact]
    public void NotReceived_only_after_the_expected_date_and_inside_the_window()
    {
        var o = Delivered(); o.Status = OrderStatuses.Shipped;
        Assert.NotNull(CaseRules.CanOpenNotReceived(o, Now.AddDays(1), Now, 30));   // too early
        Assert.Null(CaseRules.CanOpenNotReceived(o, Now.AddDays(-2), Now, 30));
        Assert.NotNull(CaseRules.CanOpenNotReceived(o, Now.AddDays(-31), Now, 30)); // too late
        o.Status = OrderStatuses.Pending;
        Assert.NotNull(CaseRules.CanOpenNotReceived(o, Now.AddDays(-2), Now, 30));  // not paid
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(30, true)]
    [InlineData(100, false)]
    public void Partial_refund_must_be_less_than_full(double amount, bool ok) =>
        Assert.Equal(ok, CaseRules.CheckPartialOffer((decimal)amount, 100m) == null);

    [Fact]
    public void Buyer_escalates_only_after_the_seller_deadline()
    {
        var r = new ReturnRequest { Status = ReturnStatuses.Requested, SellerDeadline = Now.AddHours(1) };
        Assert.False(CaseRules.BuyerCanEscalate(r, Now));
        Assert.True(CaseRules.BuyerCanEscalate(r, Now.AddHours(2)));
        r.Status = ReturnStatuses.WaitingShipment; // the seller accepted: nothing to escalate
        Assert.False(CaseRules.BuyerCanEscalate(r, Now.AddHours(2)));
        r.Status = ReturnStatuses.ItemReceived; r.SellerRefundBy = Now.AddDays(-1);
        Assert.True(CaseRules.BuyerCanEscalate(r, Now));
        Assert.True(CaseRules.SellerCanEscalate(r));

        var d = new Dispute { Status = CaseStatuses.Open, SellerDeadline = Now.AddDays(-1) };
        Assert.True(CaseRules.BuyerCanEscalate(d, Now));
        d.Status = CaseStatuses.Escalated;
        Assert.False(CaseRules.BuyerCanEscalate(d, Now));
    }

    [Fact]
    public void NotReceived_suggestion_follows_the_tracking()
    {
        Assert.Equal(CaseOutcomes.DecidedForBuyer, CaseRules.SuggestNotReceived(null).Outcome);
        Assert.Equal(CaseOutcomes.DecidedForBuyer,
            CaseRules.SuggestNotReceived(new ShippingInfo { TrackingNumber = "CE1", Status = "InTransit" }).Outcome);
        Assert.Equal(CaseOutcomes.DecidedForSeller,
            CaseRules.SuggestNotReceived(new ShippingInfo { TrackingNumber = "CE1", Status = "Delivered" }).Outcome);
    }
}
