using Finance.Analysis;

namespace Finance.Tests;

/// <summary>"Anders als sonst" names a reason only when the bookings say it for certain: each case, and none.</summary>
public class AnalysisReasonTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-7000-8000-00000000000a"), B = Guid.Parse("00000000-0000-7000-8000-00000000000b");

    private static LookMerchant Of(Guid id, decimal total, long n = 1) => new(id, n, new DateOnly(2026, 11, 5), total);

    private static IReadOnlySet<Guid> Seen(params Guid[] ids) => new HashSet<Guid>(ids);

    [Fact]
    public void The_merchant_that_makes_most_of_the_difference_is_named()
    {
        var why = LookReason.Explain(-114m, [Of(A, 180m, 3), Of(B, 60m)], [Of(A, 258m, 4), Of(B, 96m)], Seen(A, B), Seen(A, B));
        Assert.Equal(new LookReason(A, LookReason.Changed, 180m, 258m), why);
    }

    [Fact]
    public void One_booking_before_and_none_at_all_now_is_gone()
    {
        var why = LookReason.Explain(-83m, [Of(B, 20m)], [Of(A, 80m), Of(B, 23m)], Seen(B), Seen(A, B));
        Assert.Equal(LookReason.Gone, why!.Kind);
        Assert.Equal(A, why.Merchant);
    }

    [Fact]
    public void Several_bookings_before_or_a_booking_elsewhere_now_is_not_gone()
    {
        Assert.Equal(LookReason.Changed, LookReason.Explain(-80m, [], [Of(A, 80m, 2)], Seen(), Seen(A))!.Kind);
        Assert.Equal(LookReason.Changed, LookReason.Explain(-80m, [], [Of(A, 80m)], Seen(A), Seen(A))!.Kind);
    }

    [Fact]
    public void A_merchant_without_a_booking_before_is_new()
    {
        Assert.Equal(LookReason.New, LookReason.Explain(50m, [Of(A, 50m)], [], Seen(A), Seen())!.Kind);
        Assert.Equal(LookReason.Changed, LookReason.Explain(50m, [Of(A, 50m)], [], Seen(A), Seen(A))!.Kind);
    }

    [Fact]
    public void Half_the_difference_or_the_other_direction_is_no_reason()
    {
        Assert.Null(LookReason.Explain(100m, [Of(A, 50m), Of(B, 50m)], [], Seen(A, B), Seen()));
        Assert.Null(LookReason.Explain(100m, [], [Of(A, 200m)], Seen(), Seen(A)));
        Assert.Null(LookReason.Explain(100m, [new LookMerchant(null, 1, new DateOnly(2026, 11, 5), 100m)], [], Seen(), Seen()));
    }
}
