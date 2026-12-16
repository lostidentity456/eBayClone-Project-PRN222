using System.Globalization;
using CloneEbay.Data.Entities;

namespace CloneEbay.Services.Feedbacks;

/// <summary>One rating that counts (not hidden, rater not locked).</summary>
public record RatingEntry(int FromUserId, int Rating, DateTime CreatedAt);

public record RatingCounts(int Positive, int Neutral, int Negative)
{
    public int Total => Positive + Neutral + Negative;
}

public record DetailedRatings(double ItemAsDescribed, double Communication, double ShippingTime, double ShippingCharges, int Count)
{
    public double Average => Count == 0 ? 0 : (ItemAsDescribed + Communication + ShippingTime + ShippingCharges) / 4;
}

public record FeedbackSummary(int Score, RatingCounts Month1, RatingCounts Month6, RatingCounts Month12, decimal? PositivePercent)
{
    public FeedbackStar? Star => FeedbackRules.Star(Score);
}

public record FeedbackStar(string Name, string Color);

/// <summary>Feedback that a buyer gives to a seller.</summary>
public record BuyerFeedbackInput(int Rating, string? Comment, int ItemAsDescribed, int Communication, int ShippingTime, int ShippingCharges);

/// <summary>
/// The eBay feedback rules, with no database, so that unit tests can check them.
/// <list type="bullet">
/// <item>Score = positive ratings minus negative ratings. Neutral ratings give 0.</item>
/// <item>The same user counts only once per calendar week for the same kind of rating, so that
/// one buyer cannot push the score up or down with many small orders.</item>
/// <item>Positive feedback % = positive / (positive + negative), from the last 12 months.</item>
/// <item>A star shows the score level (yellow from 10, blue from 50, and so on).</item>
/// </list>
/// </summary>
public static class FeedbackRules
{
    public const int MaxCommentLength = 500;

    /// <summary>Removes ratings of the same kind from the same user in the same calendar week (keeps the first).</summary>
    public static List<RatingEntry> CountedOnce(IEnumerable<RatingEntry> entries) =>
        entries.OrderBy(e => e.CreatedAt)
            .GroupBy(e => (e.FromUserId, Week: WeekKey(e.CreatedAt), e.Rating))
            .Select(g => g.First())
            .ToList();

    public static int WeekKey(DateTime d) => ISOWeek.GetYear(d) * 100 + ISOWeek.GetWeekOfYear(d);

    public static int Score(IEnumerable<RatingEntry> entries) => CountedOnce(entries).Sum(e => Math.Sign(e.Rating));

    public static RatingCounts Counts(IEnumerable<RatingEntry> entries, DateTime since)
    {
        var list = CountedOnce(entries).Where(e => e.CreatedAt >= since).ToList();
        return new RatingCounts(list.Count(e => e.Rating > 0), list.Count(e => e.Rating == 0), list.Count(e => e.Rating < 0));
    }

    /// <summary>Positive % of the last 12 months, with one decimal. Null when there are no positive or negative ratings.</summary>
    public static decimal? PositivePercent(RatingCounts last12Months)
    {
        var rated = last12Months.Positive + last12Months.Negative;
        return rated == 0 ? null : Math.Round(last12Months.Positive * 100m / rated, 1, MidpointRounding.AwayFromZero);
    }

    public static FeedbackSummary Summarize(IReadOnlyCollection<RatingEntry> entries, DateTime now)
    {
        var m12 = Counts(entries, now.AddMonths(-12));
        return new FeedbackSummary(Score(entries), Counts(entries, now.AddMonths(-1)), Counts(entries, now.AddMonths(-6)),
            m12, PositivePercent(m12));
    }

    /// <summary>The feedback star for a score (eBay levels).</summary>
    public static FeedbackStar? Star(int score) => score switch
    {
        < 10 => null,
        < 50 => new FeedbackStar("Yellow star", "#f5c518"),
        < 100 => new FeedbackStar("Blue star", "#1e6fd9"),
        < 500 => new FeedbackStar("Turquoise star", "#20b2aa"),
        < 1000 => new FeedbackStar("Purple star", "#7b3fbf"),
        < 5000 => new FeedbackStar("Red star", "#d62828"),
        < 10000 => new FeedbackStar("Green star", "#2a9d43"),
        _ => new FeedbackStar("Shooting star", "#f5c518"),
    };

    /// <summary>Statuses where the buyer has the item, or it was sent, so the buyer can rate the transaction.</summary>
    public static readonly string[] BuyerCanRate =
        [OrderStatuses.Shipped, OrderStatuses.Delivered, OrderStatuses.Failed, OrderStatuses.Returned];

    /// <summary>Checks the time and status rules. Returns an error text, or null when feedback is possible.</summary>
    public static string? CheckWindow(OrderTable o, string role, DateTime now, int windowDays)
    {
        if (o.Status == OrderStatuses.Cancelled) return "You cannot leave feedback for a cancelled order.";
        if (role == FeedbackRoles.Buyer && !BuyerCanRate.Contains(o.Status))
            return "You can leave feedback after the seller ships the order.";
        if (role == FeedbackRoles.Seller && o.Status == OrderStatuses.Pending)
            return "You can leave feedback after the buyer pays.";
        if (o.OrderDate != null && o.OrderDate.Value.AddDays(windowDays) < now)
            return $"Feedback is possible only in the first {windowDays} days after the order.";
        return null;
    }

    /// <summary>Checks the feedback from a buyer. Free shipping always gets 5 stars for shipping charges.</summary>
    public static (BuyerFeedbackInput? Input, string? Error) Validate(BuyerFeedbackInput input, bool freeShipping)
    {
        if (input.Rating is not (FeedbackRatings.Positive or FeedbackRatings.Neutral or FeedbackRatings.Negative))
            return (null, "Choose positive, neutral or negative.");
        var comment = (input.Comment ?? "").Trim();
        if (comment.Length == 0) return (null, "Write a short comment about the transaction.");
        if (comment.Length > MaxCommentLength) return (null, $"The comment can have {MaxCommentLength} characters at most.");
        var charges = freeShipping ? 5 : input.ShippingCharges;
        if (new[] { input.ItemAsDescribed, input.Communication, input.ShippingTime, charges }.Any(x => x is < 1 or > 5))
            return (null, "Give 1 to 5 stars for each detailed seller rating.");
        return (input with { Comment = comment, ShippingCharges = charges }, null);
    }

    /// <summary>A revised rating must be better than the old one (eBay: the buyer can only improve it).</summary>
    public static string? CheckRevision(int oldRating, int newRating) =>
        newRating <= oldRating ? "A revised rating must be better than the old rating." : null;

    /// <summary>Hides the name of the other user in public lists, for example "b***1".</summary>
    public static string Mask(string? name) =>
        string.IsNullOrEmpty(name) ? "?" : name.Length <= 2 ? name[0] + "***" : name[0] + "***" + name[^1];
}
