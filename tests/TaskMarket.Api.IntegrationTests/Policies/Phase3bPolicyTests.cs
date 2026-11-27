using TaskMarket.Api.IntegrationTests.Infrastructure;
using TaskMarket.Application.Execution.Commands;
using TaskMarket.Application.Execution.Policies;
using TaskMarket.Application.Finance.Commands;
using TaskMarket.Application.Finance.Policies;
using TaskMarket.Application.Marketplace.Commands;
using TaskMarket.Application.Marketplace.Policies;
using TaskMarket.Domain.Execution;
using TaskMarket.Domain.Finance;
using static TaskMarket.Api.IntegrationTests.Policies.PolicyTests;

namespace TaskMarket.Api.IntegrationTests.Policies;

/// <summary>P16, P19, P20 and MarkTaskCompletedPolicy (D-107) send the right command; running twice is harmless.</summary>
public class Phase3bPolicyTests
{
    private static readonly Guid ContractId = Guid.NewGuid();
    private static readonly Guid TaskId = Guid.NewGuid();
    private static readonly Guid EscrowId = Guid.NewGuid();
    private static readonly DateTime AutoApproveAt = new(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc);

    private static WorkApproved Approved() =>
        new(ContractId, TaskId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100m);

    private static WorkAutoApproved AutoApproved() =>
        new(ContractId, TaskId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 100m);

    [Fact]
    public async Task P16_WorkCompleted_schedules_AutoApproveWork_at_the_completion_deadline()
    {
        var scheduler = new FakeJobScheduler();
        var evt = new WorkCompleted(ContractId, TaskId, Guid.NewGuid(), Guid.NewGuid(), 0, AutoApproveAt);

        await new AutoApproveWorkPolicy(scheduler).Handle(evt, CancellationToken.None);
        await new AutoApproveWorkPolicy(scheduler).Handle(evt, CancellationToken.None); // twice: AutoApproveWork re-checks

        scheduler.Scheduled.ShouldAllBe(j => j.Command.Equals(new AutoApproveWork(ContractId)) && j.RunAtUtc == AutoApproveAt);
    }

    [Fact]
    public async Task P19_WorkApproved_and_WorkAutoApproved_send_ReleaseEscrowFunds()
    {
        var sender = new RecordingSender();
        var policy = new ReleaseEscrowFundsPolicy(sender);

        await policy.Handle(Approved(), CancellationToken.None);
        await policy.Handle(AutoApproved(), CancellationToken.None);

        sender.Sent.ShouldBe([new ReleaseEscrowFunds(ContractId), new ReleaseEscrowFunds(ContractId)]);
    }

    [Fact]
    public async Task P20_EscrowReleased_sends_the_first_PayoutContractor_attempt()
    {
        var sender = new RecordingSender();

        await new PayoutContractorPolicy(sender).Handle(
            new EscrowReleased(EscrowId, ContractId, Guid.NewGuid(), 100m), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new PayoutContractor(EscrowId, 1));
    }

    [Fact]
    public async Task P20_ContractorPayoutFailed_sends_the_next_attempt_unless_it_was_final()
    {
        var sender = new RecordingSender();
        var policy = new PayoutContractorPolicy(sender);

        await policy.Handle(new ContractorPayoutFailed(Guid.NewGuid(), EscrowId, ContractId, Guid.NewGuid(), 2, "declined",
            Final: false, OutcomeUnknown: false), CancellationToken.None);
        await policy.Handle(new ContractorPayoutFailed(Guid.NewGuid(), EscrowId, ContractId, Guid.NewGuid(), 4, "declined",
            Final: true, OutcomeUnknown: false), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new PayoutContractor(EscrowId, 3));
    }

    [Fact]
    public async Task D107_WorkApproved_and_WorkAutoApproved_send_MarkTaskCompleted()
    {
        var sender = new RecordingSender();
        var policy = new MarkTaskCompletedPolicy(sender);

        await policy.Handle(Approved(), CancellationToken.None);
        await policy.Handle(AutoApproved(), CancellationToken.None);

        sender.Sent.ShouldBe([new MarkTaskCompleted(TaskId, ContractId), new MarkTaskCompleted(TaskId, ContractId)]);
    }
}
