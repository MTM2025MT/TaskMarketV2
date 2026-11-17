using ErrorOr;
using Mediator;
using TaskMarket.Application.Common.Events;
using TaskMarket.Application.Identity.Commands;
using TaskMarket.Application.Identity.Policies;
using TaskMarket.Domain.Identity;

namespace TaskMarket.Api.IntegrationTests.Policies;

/// <summary>Policy unit tests: the right command is sent for the right event (spec section 16).</summary>
public class PolicyTests
{
    [Fact]
    public async Task P1_AccountRegistered_sends_SendVerificationToken()
    {
        var sender = new RecordingSender();
        var accountId = Guid.NewGuid();

        await new SendVerificationTokenPolicy(sender).Handle(
            new AccountRegistered(accountId, 7, "a@example.test"), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new SendVerificationToken(accountId));
    }

    [Fact]
    public async Task P2_ContractorIdentityVerified_sends_ActivateContractor()
    {
        var sender = new RecordingSender();
        var profileId = Guid.NewGuid();

        await new ActivateContractorPolicy(sender).Handle(
            new ContractorIdentityVerified(profileId, Guid.NewGuid()), CancellationToken.None);

        sender.Sent.ShouldHaveSingleItem().ShouldBe(new ActivateContractor(profileId));
    }

    [Fact]
    public async Task Policy_throws_when_its_command_fails_so_the_outbox_retries()
    {
        var sender = new RecordingSender { Response = Error.NotFound("X.NotFound", "missing") };

        await Should.ThrowAsync<PolicyCommandFailedException>(() => new ActivateContractorPolicy(sender).Handle(
            new ContractorIdentityVerified(Guid.NewGuid(), Guid.NewGuid()), CancellationToken.None));
    }

    /// <summary>Records commands sent by a policy and returns <see cref="Response"/>.</summary>
    internal sealed class RecordingSender : ISender
    {
        public List<object> Sent { get; } = [];

        public ErrorOr<Success> Response { get; init; } = Result.Success;

        public ValueTask<TResponse> Send<TResponse>(ICommand<TResponse> command, CancellationToken cancellationToken = default)
        {
            Sent.Add(command);
            return ValueTask.FromResult((TResponse)(object)Response);
        }

        public ValueTask<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<TResponse> Send<TResponse>(IQuery<TResponse> query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<object?> Send(object message, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamQuery<TResponse> query, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamCommand<TResponse> command, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object message, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
