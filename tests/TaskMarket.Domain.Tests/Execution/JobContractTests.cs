using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Domain.Tests.Execution;

/// <summary>Rows 1.21 (the JobContract part; the Task part is in TaskItemTests) and 2.3, and the payment window guard.</summary>
public class JobContractTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan PaymentWindow = TimeSpan.FromHours(24);
    private static readonly DateTime PaymentDue = Now + PaymentWindow;

    private static JobContract Hired()
    {
        var contract = JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 150m, Now.AddDays(7),
            HireSource.DirectOffer, Guid.NewGuid(), PaymentWindow, Now).Value;
        contract.ClearDomainEvents();
        return contract;
    }

    // 1.21 System HireContractor -> ContractorHired (price, scheduled date, customer, contractor, task)
    [Fact]
    public void Given_agreement_When_HireContractor_Then_ContractorHired()
    {
        var taskId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        var contractorId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();

        var contract = JobContract.Hire(taskId, customerId, profileId, contractorId, 150m, Now.AddDays(7),
            HireSource.Bid, sourceId, PaymentWindow, Now).Value;

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorHired>();
        evt.JobContractId.ShouldBe(contract.Id);
        evt.TaskId.ShouldBe(taskId);
        evt.CustomerAccountId.ShouldBe(customerId);
        evt.ContractorProfileId.ShouldBe(profileId);
        evt.ContractorAccountId.ShouldBe(contractorId);
        evt.Price.ShouldBe(150m);
        evt.ScheduledDateUtc.ShouldBe(Now.AddDays(7));
        evt.PaymentDueAtUtc.ShouldBe(PaymentDue); // D-076
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
        contract.PaymentDueAtUtc.ShouldBe(PaymentDue);
        contract.IsActive.ShouldBeTrue();
        contract.SourceId.ShouldBe(sourceId);
        contract.CreatedAtUtc.ShouldBe(Now); // D-058
        contract.UpdatedAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void Given_non_positive_price_When_HireContractor_Then_error()
    {
        JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0m, Now, HireSource.DirectOffer,
            Guid.NewGuid(), PaymentWindow, Now).FirstError.ShouldBe(DomainErrors.JobContract.PriceMustBePositive);
    }

    // 2.3 System CancelHire -> HireCancelled
    [Fact]
    public void Given_unfunded_contract_after_the_payment_window_When_CancelHire_Then_HireCancelled()
    {
        var contract = Hired();

        contract.CancelHire(escrowFunded: false, PaymentDue).IsError.ShouldBeFalse();

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<HireCancelled>();
        evt.JobContractId.ShouldBe(contract.Id);
        evt.TaskId.ShouldBe(contract.TaskId);
        evt.CustomerAccountId.ShouldBe(contract.CustomerAccountId);
        evt.ContractorProfileId.ShouldBe(contract.ContractorProfileId);
        evt.ContractorAccountId.ShouldBe(contract.ContractorAccountId);
        evt.OccurredOnUtc.ShouldBe(PaymentDue);
        contract.Status.ShouldBe(JobContractStatus.HireCancelled);
        contract.HireCancelledAtUtc.ShouldBe(PaymentDue);
        contract.IsActive.ShouldBeFalse();
        contract.UpdatedAtUtc.ShouldBe(PaymentDue);
    }

    // P10 timer: "state moved on, do nothing" (spec section 16).
    [Fact]
    public void Given_funded_escrow_When_CancelHire_Then_nothing_happens()
    {
        var contract = Hired();

        contract.CancelHire(escrowFunded: true, PaymentDue).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldBeEmpty();
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
    }

    [Fact]
    public void Given_open_payment_window_When_CancelHire_Then_nothing_happens()
    {
        var contract = Hired();

        contract.CancelHire(escrowFunded: false, PaymentDue.AddTicks(-1)).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldBeEmpty();
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
    }

    [Fact]
    public void Given_cancelled_hire_When_CancelHire_again_Then_nothing_happens()
    {
        var contract = Hired();
        contract.CancelHire(false, PaymentDue);
        contract.ClearDomainEvents();

        contract.CancelHire(false, PaymentDue.AddHours(1)).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldBeEmpty();
        contract.HireCancelledAtUtc.ShouldBe(PaymentDue);
    }

    // Row 2.1 / 2.2: "within the payment window".
    [Fact]
    public void Given_open_window_When_EnsureAwaitingPayment_Then_success()
    {
        Hired().EnsureAwaitingPayment(PaymentDue.AddTicks(-1)).IsError.ShouldBeFalse();
    }

    [Fact]
    public void Given_window_ended_When_EnsureAwaitingPayment_Then_PaymentWindowClosed()
    {
        Hired().EnsureAwaitingPayment(PaymentDue).FirstError.ShouldBe(DomainErrors.JobContract.PaymentWindowClosed);
    }

    [Fact]
    public void Given_cancelled_hire_When_EnsureAwaitingPayment_Then_NotAwaitingPayment()
    {
        var contract = Hired();
        contract.CancelHire(false, PaymentDue);

        contract.EnsureAwaitingPayment(Now).FirstError.ShouldBe(DomainErrors.JobContract.NotAwaitingPayment);
    }
}
