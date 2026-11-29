using TaskMarket.Domain.Common;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Domain.Tests.Identity;

/// <summary>Row 2.9 PenalizeContractor, the penalty ladder (§9), fines and the payout deduction (D-123 … D-125).</summary>
public class ContractorPenaltyTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 9, 0, 0, DateTimeKind.Utc);
    private static readonly PenaltyLadder Ladder = new(1, 2, 5, 6);

    private static ContractorProfile Active()
    {
        var profile = ContractorProfile.Submit(Guid.NewGuid(), "Bob", "+1 555 0100", null, "Oslo", [1],
            ["https://docs.example/id.pdf"], Now).Value;
        profile.VerifyIdentity(Now);
        profile.Activate(Now);
        profile.ClearDomainEvents();
        return profile;
    }

    [Fact]
    public void Given_penalties_When_they_add_up_Then_warning_then_fines_then_suspension()
    {
        var profile = Active();
        var events = new List<Type>();

        for (var i = 1; i <= 7; i++)
        {
            profile.Penalize(Guid.NewGuid(), PenaltyReason.NoShow, Ladder, 50m, Now).ShouldBeTrue();
            events.AddRange(profile.DomainEvents.Select(e => e.GetType()));
            profile.ClearDomainEvents();
        }

        events.ShouldBe([
            typeof(ContractorWarned), typeof(ContractorFined), typeof(ContractorFined), typeof(ContractorFined),
            typeof(ContractorFined), typeof(ContractorSuspended), typeof(ContractorSuspended),
        ]);
        profile.PenaltyCount.ShouldBe(7);
        profile.Penalties.Select(p => p.Level).ShouldBe([
            PenaltyLevel.Warning, PenaltyLevel.Fine, PenaltyLevel.Fine, PenaltyLevel.Fine, PenaltyLevel.Fine,
            PenaltyLevel.Suspension, PenaltyLevel.Suspension,
        ]);
        profile.Penalties.Sum(p => p.FineAmount).ShouldBe(200m);
        profile.IsSuspended.ShouldBeTrue();
        profile.IsAvailableForMatching.ShouldBeFalse();
    }

    // O: the same contract never creates two penalties.
    [Fact]
    public void Given_penalty_for_a_contract_When_penalized_again_for_it_Then_nothing_happens()
    {
        var profile = Active();
        var contract = Guid.NewGuid();
        profile.Penalize(contract, PenaltyReason.WithdrewFromTask, Ladder, 50m, Now);
        profile.ClearDomainEvents();

        profile.Penalize(contract, PenaltyReason.WithdrewFromTask, Ladder, 50m, Now).ShouldBeFalse();

        profile.PenaltyCount.ShouldBe(1);
        profile.DomainEvents.ShouldBeEmpty();
    }

    // D-123: after a lift, the next penalty (7th) suspends again; the count is never reset.
    [Fact]
    public void Given_suspension_When_lifted_Then_available_again_and_the_next_penalty_suspends_again()
    {
        var profile = Active();
        for (var i = 0; i < 6; i++)
        {
            profile.Penalize(Guid.NewGuid(), PenaltyReason.NoShow, Ladder, 50m, Now);
        }

        profile.ClearDomainEvents();
        var admin = Guid.NewGuid();

        profile.LiftSuspension(admin, Now).IsError.ShouldBeFalse();

        profile.IsSuspended.ShouldBeFalse();
        profile.IsAvailableForMatching.ShouldBeTrue();
        profile.PenaltyCount.ShouldBe(6);
        profile.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorSuspensionLifted>().AdminAccountId.ShouldBe(admin);
        profile.LiftSuspension(admin, Now).FirstError.ShouldBe(DomainErrors.ContractorProfile.NotSuspended);

        profile.Penalize(Guid.NewGuid(), PenaltyReason.LostDispute, Ladder, 50m, Now);
        profile.IsSuspended.ShouldBeTrue();
    }

    // ---- Fines (owner rule 7)

    [Fact]
    public void Given_open_fine_When_collected_from_payouts_Then_never_more_than_open_and_paid_at_the_end()
    {
        var fine = ContractorFine.Open(Guid.NewGuid(), Guid.NewGuid(), 50m, Now).Value;
        fine.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorFineOpened>();

        fine.Collect(30m, Guid.NewGuid(), Now).ShouldBe(30m);
        fine.OpenAmount.ShouldBe(20m);
        fine.Status.ShouldBe(ContractorFineStatus.Open);

        fine.Collect(100m, Guid.NewGuid(), Now).ShouldBe(20m);
        fine.OpenAmount.ShouldBe(0m);
        fine.Status.ShouldBe(ContractorFineStatus.Paid);
        fine.Collect(10m, Guid.NewGuid(), Now).ShouldBe(0m);
        fine.Collect(-5m, Guid.NewGuid(), Now).ShouldBe(0m);
        fine.DomainEvents.OfType<ContractorFineCollected>().Select(e => e.Amount).ShouldBe([30m, 20m]);
    }

    // P: fee first, then the fine; the payout never goes below 0.
    [Fact]
    public void Given_payout_When_fines_are_deducted_Then_fee_plus_fines_plus_net_equal_gross_and_never_below_zero()
    {
        var payout = Payout.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 70m, 10m, Now).Value;
        payout.NetAmount.ShouldBe(63m);

        payout.DeductFines(64m, Now).FirstError.ShouldBe(DomainErrors.Payout.FineTooLarge);
        payout.DeductFines(50m, Now).IsError.ShouldBeFalse();

        payout.FineDeducted.ShouldBe(50m);
        payout.NetAmount.ShouldBe(13m);
        (payout.PlatformFee + payout.FineDeducted + payout.NetAmount).ShouldBe(payout.GrossAmount);
    }

    [Fact]
    public void Given_fines_take_everything_When_completed_without_transfer_Then_paid_out_with_no_gateway_reference()
    {
        var payout = Payout.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 10m, 10m, Now).Value;
        payout.DeductFines(9m, Now).IsError.ShouldBeFalse();

        payout.CompleteWithoutTransfer(Now);

        payout.Status.ShouldBe(PayoutStatus.PaidOut);
        payout.GatewayReference.ShouldBe(Payout.NoTransferReference);
        payout.DomainEvents.OfType<ContractorPaidOut>().Single().NetAmount.ShouldBe(0m);
    }

    [Fact]
    public void Given_payout_already_called_When_fines_deducted_Then_refused()
    {
        var payout = Payout.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100m, 10m, Now).Value;
        payout.RecordOutcomeUnknown(1, 3, Now);

        payout.DeductFines(10m, Now).IsError.ShouldBeTrue();
        payout.NetAmount.ShouldBe(90m);
    }
}
