using CloneEbay.Data.Entities;
using CloneEbay.Services.Feedbacks;

namespace CloneEbay.Tests;

/// <summary>Rules of transaction feedback (see FeedbackRules).</summary>
public class FeedbackRulesTests
{
    // Monday 1 June 2026, so that "+2 days" is still the same calendar week.
    private static readonly DateTime Mon = new(2026, 6, 1, 10, 0, 0);
    private const int A = 1, B = 2, C = 3;

    private static RatingEntry E(int from, int rating, DateTime at) => new(from, rating, at);

    [Fact]
    public void Score_is_positives_minus_negatives()
    {
        var list = new[] { E(A, 1, Mon), E(B, 1, Mon), E(C, -1, Mon), E(A, 0, Mon.AddDays(8)) };
        Assert.Equal(1, FeedbackRules.Score(list));
    }

    [Fact]
    public void Same_member_counts_once_per_week()
    {
        // Three positives from A in the same week count as one. A new week counts again.
        var list = new[] { E(A, 1, Mon), E(A, 1, Mon.AddDays(1)), E(A, 1, Mon.AddDays(2)), E(A, 1, Mon.AddDays(7)) };
        Assert.Equal(2, FeedbackRules.Score(list));
    }

    [Fact]
    public void Positive_and_negative_from_same_member_in_one_week_both_count()
    {
        var list = new[] { E(A, 1, Mon), E(A, -1, Mon.AddDays(1)) };
        Assert.Equal(0, FeedbackRules.Score(list));
        Assert.Equal(new RatingCounts(1, 0, 1), FeedbackRules.Counts(list, Mon.AddDays(-1)));
    }

    [Fact]
    public void Positive_percent_ignores_neutral_and_old_ratings()
    {
        var now = Mon;
        var list = new List<RatingEntry>
        {
            E(A, 1, now.AddDays(-10)), E(B, 1, now.AddDays(-20)), E(C, 1, now.AddDays(-30)),
            E(4, -1, now.AddDays(-40)), E(5, 0, now.AddDays(-50)),
            E(6, -1, now.AddMonths(-13)),   // older than 12 months: not in the percent
        };
        var s = FeedbackRules.Summarize(list, now);
        Assert.Equal(75.0m, s.PositivePercent);       // 3 / (3 + 1)
        Assert.Equal(new RatingCounts(3, 1, 1), s.Month12);
        Assert.Equal(3, s.Month1.Total);               // the last 30 days
        Assert.Equal(1, s.Score);                       // 3 - 2: the score uses all time
    }

    [Fact]
    public void No_rated_feedback_means_no_percent() =>
        Assert.Null(FeedbackRules.PositivePercent(new RatingCounts(0, 3, 0)));

    [Theory]
    [InlineData(9, null)]
    [InlineData(10, "Yellow star")]
    [InlineData(50, "Blue star")]
    [InlineData(100, "Turquoise star")]
    [InlineData(500, "Purple star")]
    [InlineData(1000, "Red star")]
    [InlineData(5000, "Green star")]
    [InlineData(10000, "Shooting star")]
    public void Star_follows_score(int score, string? star) => Assert.Equal(star, FeedbackRules.Star(score)?.Name);

    private static OrderTable Order(string status, int daysAgo) => new() { Status = status, OrderDate = Mon.AddDays(-daysAgo) };

    [Fact]
    public void Buyer_can_rate_only_after_shipping_and_within_60_days()
    {
        Assert.NotNull(FeedbackRules.CheckWindow(Order(OrderStatuses.Processing, 1), FeedbackRoles.Buyer, Mon, 60));
        Assert.Null(FeedbackRules.CheckWindow(Order(OrderStatuses.Shipped, 1), FeedbackRoles.Buyer, Mon, 60));
        Assert.Null(FeedbackRules.CheckWindow(Order(OrderStatuses.Delivered, 60), FeedbackRoles.Buyer, Mon, 60));
        Assert.NotNull(FeedbackRules.CheckWindow(Order(OrderStatuses.Delivered, 61), FeedbackRoles.Buyer, Mon, 60));
        Assert.NotNull(FeedbackRules.CheckWindow(Order(OrderStatuses.Cancelled, 1), FeedbackRoles.Buyer, Mon, 60));
    }

    [Fact]
    public void Seller_can_rate_after_payment()
    {
        Assert.NotNull(FeedbackRules.CheckWindow(Order(OrderStatuses.Pending, 1), FeedbackRoles.Seller, Mon, 60));
        Assert.Null(FeedbackRules.CheckWindow(Order(OrderStatuses.Processing, 1), FeedbackRoles.Seller, Mon, 60));
    }

    [Fact]
    public void Feedback_needs_comment_and_valid_stars()
    {
        Assert.NotNull(FeedbackRules.Validate(new BuyerFeedbackInput(1, "  ", 5, 5, 5, 5), false).Error);
        Assert.NotNull(FeedbackRules.Validate(new BuyerFeedbackInput(2, "ok", 5, 5, 5, 5), false).Error);
        Assert.NotNull(FeedbackRules.Validate(new BuyerFeedbackInput(1, "ok", 0, 5, 5, 5), false).Error);
        Assert.NotNull(FeedbackRules.Validate(new BuyerFeedbackInput(1, new string('x', 501), 5, 5, 5, 5), false).Error);
        var (ok, err) = FeedbackRules.Validate(new BuyerFeedbackInput(-1, " Broken item ", 1, 2, 3, 4), false);
        Assert.Null(err);
        Assert.Equal("Broken item", ok!.Comment);
    }

    [Fact]
    public void Free_shipping_gets_five_stars_for_charges()
    {
        var (ok, _) = FeedbackRules.Validate(new BuyerFeedbackInput(1, "ok", 5, 5, 5, 1), freeShipping: true);
        Assert.Equal(5, ok!.ShippingCharges);
    }

    [Fact]
    public void Revision_can_only_improve_the_rating()
    {
        Assert.Null(FeedbackRules.CheckRevision(-1, 1));
        Assert.Null(FeedbackRules.CheckRevision(-1, 0));
        Assert.Null(FeedbackRules.CheckRevision(0, 1));
        Assert.NotNull(FeedbackRules.CheckRevision(0, 0));
        Assert.NotNull(FeedbackRules.CheckRevision(0, -1));
    }
}
