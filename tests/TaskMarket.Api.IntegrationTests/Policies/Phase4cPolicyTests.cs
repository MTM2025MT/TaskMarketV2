using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Policies;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Finance.Policies;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Policies;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using TaskMarket.Domain.Identity;
using static TaskMarket.Api.IntegrationTests.Policies.PolicyTests;

namespace TaskMarket.Api.IntegrationTests.Policies;

/// <summary>P14 (penalty), P17 to P22 of Phase 4c and the fine and suspension policies send the right command.</summary>
public class Phase4cPolicyTests
{
    private static readonly Guid ContractId = Guid.NewGuid();
    private static readonly Guid TaskId = Guid.NewGuid();
    private static readonly Guid ProfileId = Guid.NewGuid();
    private static readonly Guid TicketId = Guid.NewGuid();
    private static readonly DateTime WindowEnd = DateTime.UtcNow.AddDays(2);

    private static WorkRejected Rejected() => new(ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid(), 100m, WindowEnd);

    [Fact]
    public async Task P14_Contractor_at_fault_sends_RefundEscrowInFull_and_PenalizeContractor()
    {
        var sender = new RecordingSender();
        var policy = new RefundAndPenalizeContractorPolicy(sender);

        await policy.Handle(new ContractorNoShow(ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid(), 100m, WindowEnd),
            CancellationToken.None);
        await policy.Handle(new DisputeResolvedForCustomer(TicketId, ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid()),
            CancellationToken.None);

        sender.Sent.ShouldBe([
            RefundEscrowInFull.ForEndedContract(ContractId), new PenalizeContractor(ProfileId, ContractId),
            RefundEscrowInFull.ForEndedContract(ContractId), new PenalizeContractor(ProfileId, ContractId),
        ]);
    }

    [Fact]
    public async Task P17_WorkRejected_schedules_the_full_refund_at_the_window_end()
    {
        var scheduler = new FakeJobScheduler();

        await new RefundAfterRejectionPolicy(scheduler).Handle(Rejected(), CancellationToken.None);

        scheduler.Scheduled.ShouldHaveSingleItem().ShouldBe((RefundEscrowInFull.ForEndedContract(ContractId), WindowEnd));
    }

    [Fact]
    public async Task P18_DisputeRaised_sends_FreezeEscrow_and_MarkContractDisputed()
    {
        var sender = new RecordingSender();

        await new FreezeEscrowPolicy(sender).Handle(
            new DisputeRaised(TicketId, ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid(), DisputeSide.Contractor),
            CancellationToken.None);

        sender.Sent.ShouldBe([new FreezeEscrow(ContractId), new MarkContractDisputed(ContractId, TicketId)]);
    }

    [Fact]
    public async Task P19_and_completion_on_DisputeResolvedForContractor()
    {
        var sender = new RecordingSender();
        var won = new DisputeResolvedForContractor(TicketId, ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid());

        await new ReleaseEscrowFundsPolicy(sender).Handle(won, CancellationToken.None);
        await new MarkTaskCompletedPolicy(sender).Handle(won, CancellationToken.None);

        sender.Sent.ShouldBe([new ReleaseEscrowFunds(ContractId), new MarkTaskCompleted(TaskId, ContractId)]);
    }

    [Fact]
    public async Task P20_EscrowSplit_pays_the_contractor_part_and_nothing_for_a_zero_part()
    {
        var sender = new RecordingSender();
        var policy = new PayoutContractorPolicy(sender);
        var escrowId = Guid.NewGuid();

        await policy.Handle(new EscrowSplit(escrowId, ContractId, Guid.NewGuid(), 30m, 70m), CancellationToken.None);
        await policy.Handle(new EscrowSplit(Guid.NewGuid(), ContractId, Guid.NewGuid(), 0.01m, 0m), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new PayoutContractor(escrowId, 1));
    }

    [Fact]
    public async Task P21_DisputeResolvedWithSplit_sends_SplitEscrowFunds()
    {
        var sender = new RecordingSender();

        await new SplitEscrowFundsPolicy(sender).Handle(
            new DisputeResolvedWithSplit(TicketId, ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid(), 70), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new SplitEscrowFunds(ContractId));
    }

    [Fact]
    public async Task P22_closes_after_a_ruling_for_the_customer_or_a_split_and_at_the_end_of_a_rejection_window()
    {
        var sender = new RecordingSender();
        var scheduler = new FakeJobScheduler();
        var policy = new CloseTaskPolicy(sender, scheduler);

        await policy.Handle(new DisputeResolvedForCustomer(TicketId, ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid()),
            CancellationToken.None);
        await policy.Handle(new DisputeResolvedWithSplit(TicketId, ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid(), 50),
            CancellationToken.None);
        await policy.Handle(Rejected(), CancellationToken.None);

        sender.Sent.ShouldBe([new CloseTask(TaskId, ContractId), new CloseTask(TaskId, ContractId)]);
        scheduler.Scheduled.ShouldHaveSingleItem().ShouldBe((new CloseTask(TaskId, ContractId), WindowEnd));
    }

    [Fact]
    public async Task Fines_and_suspension_policies_send_their_commands()
    {
        var sender = new RecordingSender();

        await new OpenContractorFinePolicy(sender).Handle(new ContractorFined(ProfileId, Guid.NewGuid(), ContractId, 2, 50m),
            CancellationToken.None);
        var suspension = new SuspendedContractorPolicy(sender);
        await suspension.Handle(new ContractorSuspended(ProfileId, Guid.NewGuid(), ContractId, 6, WindowEnd), CancellationToken.None);
        await suspension.Handle(new ContractMarkedFunded(ContractId, TaskId, Guid.NewGuid(), 100m, WindowEnd, WindowEnd, ProfileId),
            CancellationToken.None);
        await suspension.Handle(new ContractMarkedFunded(ContractId, TaskId, Guid.NewGuid(), 100m), CancellationToken.None); // old event
        await suspension.Handle(new ContractCancelledForSuspension(ContractId, TaskId, Guid.NewGuid(), ProfileId, Guid.NewGuid(), 100m, null),
            CancellationToken.None);

        sender.Sent.ShouldBe([
            new OpenContractorFine(ProfileId, ContractId, 50m),
            new CancelContractsForSuspension(ProfileId),
            new CancelContractsForSuspension(ProfileId),
            RefundEscrowInFull.ForEndedContract(ContractId),
            new ReturnTaskToDraft(TaskId, null, null, ContractId),
        ]);
    }
}
