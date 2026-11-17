using TaskMarket.Domain.Common;
using TaskMarket.Domain.Execution;

namespace TaskMarket.Domain.Tests.Execution;

/// <summary>Row 1.21 (the JobContract part; the Task part is in TaskItemTests).</summary>
public class JobContractTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);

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
            HireSource.Bid, sourceId, Now).Value;

        var evt = contract.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ContractorHired>();
        evt.JobContractId.ShouldBe(contract.Id);
        evt.TaskId.ShouldBe(taskId);
        evt.CustomerAccountId.ShouldBe(customerId);
        evt.ContractorProfileId.ShouldBe(profileId);
        evt.ContractorAccountId.ShouldBe(contractorId);
        evt.Price.ShouldBe(150m);
        evt.ScheduledDateUtc.ShouldBe(Now.AddDays(7));
        contract.Status.ShouldBe(JobContractStatus.AwaitingPayment);
        contract.SourceId.ShouldBe(sourceId);
        contract.CreatedAtUtc.ShouldBe(Now); // D-058
        contract.UpdatedAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void Given_non_positive_price_When_HireContractor_Then_error()
    {
        JobContract.Hire(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0m, Now, HireSource.DirectOffer,
            Guid.NewGuid(), Now).FirstError.ShouldBe(DomainErrors.JobContract.PriceMustBePositive);
    }
}
