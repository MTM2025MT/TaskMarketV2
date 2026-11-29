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

/// <summary>P12 to P15, P20 (partial refund) and P22 of Phase 4b send the right command; running twice is harmless.</summary>
public class Phase4bPolicyTests
{
    private static readonly Guid ContractId = Guid.NewGuid();
    private static readonly Guid TaskId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid EscrowId = Guid.NewGuid();
    private static readonly DateTime Scheduled = DateTime.UtcNow.AddDays(2);

    private static TaskCancelledByContractor Withdrawn() =>
        new(ContractId, TaskId, CustomerId, Guid.NewGuid(), Guid.NewGuid(), 100m, Scheduled, Scheduled.AddDays(-1));

    private static ContractorNoShow NoShow() =>
        new(ContractId, TaskId, CustomerId, Guid.NewGuid(), Guid.NewGuid(), 100m, Scheduled);

    private static TaskCancelledByCustomer CancelledByCustomer() =>
        new(ContractId, TaskId, CustomerId, Guid.NewGuid(), Guid.NewGuid(), 100m, Scheduled, Scheduled.AddDays(-1));

    [Fact]
    public async Task P12_ContractMarkedFunded_schedules_the_reminder_at_the_date_and_the_no_show_after_the_grace_period()
    {
        var scheduler = new FakeJobScheduler();
        var noShowAt = Scheduled.AddHours(2);
        var policy = new MarkContractorNoShowPolicy(scheduler, new FakeClock());

        await policy.Handle(new ContractMarkedFunded(ContractId, TaskId, EscrowId, 100m, Scheduled, noShowAt), CancellationToken.None);
        await policy.Handle(new ContractMarkedFunded(ContractId, TaskId, EscrowId, 100m), CancellationToken.None); // pre-4b event

        scheduler.Scheduled.Select(j => (j.Command, j.RunAtUtc)).ShouldBe([
            (new RemindContractorToStartWork(ContractId), Scheduled),
            (new MarkContractorNoShow(ContractId), noShowAt),
        ]);
    }

    [Fact]
    public async Task P12_A_contract_funded_after_its_date_gets_the_reminder_at_once()
    {
        var scheduler = new FakeJobScheduler();
        var clock = new FakeClock();
        var past = clock.UtcNow.AddHours(-1);

        await new MarkContractorNoShowPolicy(scheduler, clock).Handle(
            new ContractMarkedFunded(ContractId, TaskId, EscrowId, 100m, past, clock.UtcNow.AddHours(2)), CancellationToken.None);

        var reminder = scheduler.Scheduled.First(j => j.Command is RemindContractorToStartWork);
        reminder.RunAtUtc.ShouldBeGreaterThan(past);
    }

    [Fact]
    public async Task P13_TaskCancelledByCustomer_sends_RefundEscrowMinusCancellationFee()
    {
        var sender = new RecordingSender();

        await new RefundEscrowMinusCancellationFeePolicy(sender).Handle(CancelledByCustomer(), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new RefundEscrowMinusCancellationFee(ContractId));
    }

    [Fact]
    public async Task P14_Contractor_cancel_and_no_show_send_RefundEscrowInFull_for_the_contract()
    {
        var sender = new RecordingSender();
        var policy = new RefundAndPenalizeContractorPolicy(sender);

        await policy.Handle(Withdrawn(), CancellationToken.None);
        await policy.Handle(NoShow(), CancellationToken.None);

        sender.Sent.Where(c => c is RefundEscrowInFull).ShouldBe(
            [RefundEscrowInFull.ForEndedContract(ContractId), RefundEscrowInFull.ForEndedContract(ContractId)]);
    }

    [Fact]
    public async Task P15_ContractorNoShow_sends_IssueDiscountCredit()
    {
        var sender = new RecordingSender();

        await new IssueDiscountCreditPolicy(sender).Handle(NoShow(), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new IssueDiscountCredit(CustomerId, ContractId));
    }

    [Fact]
    public async Task P20_EscrowPartiallyRefunded_sends_the_first_PayoutContractor_attempt()
    {
        var sender = new RecordingSender();

        await new PayoutContractorPolicy(sender).Handle(
            new EscrowPartiallyRefunded(EscrowId, ContractId, CustomerId, 90m, 10m), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new PayoutContractor(EscrowId, 1));
    }

    [Fact]
    public async Task P22_Contractor_cancel_no_show_and_customer_cancel_send_CloseTask()
    {
        var sender = new RecordingSender();
        var policy = new CloseTaskPolicy(sender, new FakeJobScheduler());

        await policy.Handle(Withdrawn(), CancellationToken.None);
        await policy.Handle(NoShow(), CancellationToken.None);
        await policy.Handle(CancelledByCustomer(), CancellationToken.None);

        sender.Sent.ShouldAllBe(c => c.Equals(new CloseTask(TaskId, ContractId)));
        sender.Sent.Count.ShouldBe(3);
    }
}
