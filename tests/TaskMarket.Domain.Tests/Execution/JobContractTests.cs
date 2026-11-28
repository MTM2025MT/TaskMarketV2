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

    // ---- D-079 (owner review): MarkContractFunded -> ContractMarkedFunded, checked against the escrow (D-089)

    private static readonly Guid EscrowId = Guid.NewGuid();

    [Fact]
    public void Given_funded_escrow_of_this_contract_with_the_price_When_MarkFunded_Then_ContractMarkedFunded()
    {
        var contract = Hired();

        contract.MarkFunded(EscrowId, contract.Id, escrowIsFunded: true, 150m, TimeSpan.FromHours(2), Now.AddMinutes(5)).IsError.ShouldBeFalse();

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractMarkedFunded>();
        evt.JobContractId.ShouldBe(contract.Id);
        evt.TaskId.ShouldBe(contract.TaskId);
        evt.EscrowPaymentId.ShouldBe(EscrowId);
        evt.Amount.ShouldBe(150m);
        contract.Status.ShouldBe(JobContractStatus.Funded);
        contract.FundedAtUtc.ShouldBe(Now.AddMinutes(5));
        contract.IsActive.ShouldBeTrue();
        contract.EnsureAwaitingPayment(Now).FirstError.ShouldBe(DomainErrors.JobContract.NotAwaitingPayment);
    }

    [Fact]
    public void Given_funded_contract_When_MarkFunded_again_Then_nothing_happens()
    {
        var contract = Hired();
        contract.MarkFunded(EscrowId, contract.Id, true, 150m, TimeSpan.FromHours(2), Now);
        contract.ClearDomainEvents();

        contract.MarkFunded(EscrowId, contract.Id, true, 150m, TimeSpan.FromHours(2), Now.AddHours(1)).IsError.ShouldBeFalse();

        contract.DomainEvents.ShouldBeEmpty();
        contract.FundedAtUtc.ShouldBe(Now);
    }

    // A confirmation that arrives after the payment window (D-073) still funds the contract.
    [Fact]
    public void Given_window_ended_but_hire_not_cancelled_When_MarkFunded_Then_Funded()
    {
        var contract = Hired();

        contract.MarkFunded(EscrowId, contract.Id, true, 150m, TimeSpan.FromHours(2), PaymentDue.AddHours(2)).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.Funded);
    }

    [Fact]
    public void Given_escrow_of_another_contract_When_MarkFunded_Then_refused()
    {
        var contract = Hired();

        contract.MarkFunded(EscrowId, Guid.NewGuid(), true, 150m, TimeSpan.FromHours(2), Now).FirstError
            .ShouldBe(DomainErrors.JobContract.EscrowOfAnotherContract);
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
        contract.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_escrow_not_funded_When_MarkFunded_Then_refused()
    {
        var contract = Hired();

        contract.MarkFunded(EscrowId, contract.Id, false, 150m, TimeSpan.FromHours(2), Now).FirstError.ShouldBe(DomainErrors.JobContract.EscrowNotFunded);
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
    }

    [Theory]
    [InlineData(149.99)]
    [InlineData(150.01)]
    public void Given_captured_amount_differs_from_the_price_When_MarkFunded_Then_refused(decimal amount)
    {
        var contract = Hired();

        contract.MarkFunded(EscrowId, contract.Id, true, amount, TimeSpan.FromHours(2), Now).FirstError
            .ShouldBe(DomainErrors.JobContract.FundedAmountMismatch);
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
    }

    [Fact]
    public void Given_cancelled_hire_When_MarkFunded_Then_refused()
    {
        var contract = Hired();
        contract.CancelHire(false, PaymentDue);

        contract.MarkFunded(EscrowId, contract.Id, true, 150m, TimeSpan.FromHours(2), PaymentDue).FirstError
            .ShouldBe(DomainErrors.JobContract.NotAwaitingPayment);
    }

    // ---- D-086: cancellation at the confirmation deadline when the payment could not be confirmed

    private static readonly TimeSpan Cutoff = TimeSpan.FromHours(6);

    [Fact]
    public void Confirmation_deadline_is_the_scheduled_date_minus_the_cutoff()
    {
        var contract = Hired();

        contract.ConfirmationDeadline(Cutoff).ShouldBe(Now.AddDays(7) - Cutoff);
    }

    [Fact]
    public void Given_deadline_reached_When_CancelHireForUnconfirmedPayment_Then_HireCancelled_with_PaymentUnconfirmed()
    {
        var contract = Hired();
        var deadline = contract.ConfirmationDeadline(Cutoff);

        contract.CancelHireForUnconfirmedPayment(deadline, deadline).IsError.ShouldBeFalse();

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<HireCancelled>();
        evt.PaymentUnconfirmed.ShouldBeTrue();
        contract.Status.ShouldBe(JobContractStatus.HireCancelled);
        contract.HireCancelledAtUtc.ShouldBe(deadline);
    }

    // A job very soon after the hire: the deadline comes before the end of the payment window, and still cancels.
    [Fact]
    public void Given_deadline_before_the_payment_window_ends_When_CancelHireForUnconfirmedPayment_Then_HireCancelled()
    {
        var contract = JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 150m, Now.AddHours(10),
            HireSource.DirectOffer, Guid.NewGuid(), PaymentWindow, Now).Value;
        var deadline = contract.ConfirmationDeadline(Cutoff);
        deadline.ShouldBeLessThan(contract.PaymentDueAtUtc);

        contract.CancelHireForUnconfirmedPayment(deadline, deadline);

        contract.Status.ShouldBe(JobContractStatus.HireCancelled);
    }

    [Fact]
    public void Given_deadline_not_reached_or_state_moved_on_When_CancelHireForUnconfirmedPayment_Then_nothing_happens()
    {
        var early = Hired();
        var deadline = early.ConfirmationDeadline(Cutoff);
        early.CancelHireForUnconfirmedPayment(deadline, deadline.AddTicks(-1));
        early.Status.ShouldBe(JobContractStatus.AwaitingPayment);
        early.DomainEvents.ShouldBeEmpty();

        var funded = Hired();
        funded.MarkFunded(EscrowId, funded.Id, true, 150m, TimeSpan.FromHours(2), Now);
        funded.ClearDomainEvents();
        funded.CancelHireForUnconfirmedPayment(deadline, deadline.AddDays(1));
        funded.Status.ShouldBe(JobContractStatus.Funded);
        funded.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Given_funded_contract_When_CancelHire_Then_nothing_happens()
    {
        var contract = Hired();
        contract.MarkFunded(EscrowId, contract.Id, true, 150m, TimeSpan.FromHours(2), Now);
        contract.ClearDomainEvents();

        contract.CancelHire(escrowFunded: false, PaymentDue.AddHours(1)).IsError.ShouldBeFalse();

        contract.Status.ShouldBe(JobContractStatus.Funded);
        contract.DomainEvents.ShouldBeEmpty();
    }
}
