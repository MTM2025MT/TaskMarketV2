using TaskMarket.Infrastructure.Jobs;

namespace TaskMarket.Api.IntegrationTests.Policies;

/// <summary>D-085: timer jobs (P4, P6, P10) must never run before their deadline.</summary>
public class HangfireScheduleTests
{
    private static readonly DateTime WholeSecond = new(2026, 11, 19, 1, 58, 36, DateTimeKind.Utc);

    [Fact]
    public void A_deadline_on_a_whole_second_is_kept()
    {
        HangfireSchedule.NotBefore(WholeSecond).UtcDateTime.ShouldBe(WholeSecond);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2_000_000)]
    [InlineData(9_999_999)]
    public void A_deadline_inside_a_second_moves_up_to_the_next_second(long ticks)
    {
        var deadline = WholeSecond.AddTicks(ticks);

        var runAt = HangfireSchedule.NotBefore(deadline);

        runAt.UtcDateTime.ShouldBe(WholeSecond.AddSeconds(1));
        runAt.UtcDateTime.ShouldBeGreaterThanOrEqualTo(deadline);
        runAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void A_deadline_read_back_without_a_kind_is_treated_as_utc()
    {
        var unspecified = DateTime.SpecifyKind(WholeSecond, DateTimeKind.Unspecified);

        HangfireSchedule.NotBefore(unspecified).UtcDateTime.ShouldBe(WholeSecond);
    }
}
