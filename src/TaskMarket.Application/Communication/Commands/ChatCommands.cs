using ErrorOr;
using FluentValidation;
using Mediator;
using TaskMarket.Application.Common.Abstractions;
using TaskMarket.Application.Communication.Abstractions;
using TaskMarket.Domain.Common;
using TaskMarket.Domain.Communication;

namespace TaskMarket.Application.Communication.Commands;

/// <summary>
/// 1.23 System OpenChatChannel -> ChatChannelCreated (sent by P3). One channel per customer-contractor-task;
/// an existing channel is reused (spec section 15), so running it twice is harmless.
/// </summary>
public sealed record OpenChatChannel(Guid TaskId, Guid CustomerAccountId, Guid ContractorProfileId, Guid ContractorAccountId)
    : ICommand<ErrorOr<Success>>;

/// <summary>1.24 Customer or Contractor SendMessage -> MessageSent.</summary>
public sealed record SendMessage(Guid SenderAccountId, Guid ChatChannelId, string Text) : ICommand<ErrorOr<SendMessageResult>>;

public sealed record SendMessageResult(Guid MessageId);

/// <summary>1.25 Customer or Contractor MarkMessageAsRead -> MessageRead.</summary>
public sealed record MarkMessageAsRead(Guid ReaderAccountId, Guid ChatChannelId, Guid MessageId) : ICommand<ErrorOr<Success>>;

public sealed class SendMessageValidator : AbstractValidator<SendMessage>
{
    public SendMessageValidator()
    {
        RuleFor(x => x.SenderAccountId).NotEmpty();
        RuleFor(x => x.ChatChannelId).NotEmpty();
        RuleFor(x => x.Text).NotEmpty().MaximumLength(ChatChannel.MaxMessageLength);
    }
}

public sealed class OpenChatChannelHandler(
    IChatChannelRepository channels,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<OpenChatChannel, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(OpenChatChannel command, CancellationToken cancellationToken)
    {
        var existing = await channels.FindAsync(command.TaskId, command.CustomerAccountId, command.ContractorProfileId,
            cancellationToken);
        if (existing is not null)
        {
            return Result.Success;
        }

        channels.Add(ChatChannel.Open(command.TaskId, command.CustomerAccountId, command.ContractorProfileId,
            command.ContractorAccountId, clock.UtcNow));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

public sealed class SendMessageHandler(
    IChatChannelRepository channels,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<SendMessage, ErrorOr<SendMessageResult>>
{
    public async ValueTask<ErrorOr<SendMessageResult>> Handle(SendMessage command, CancellationToken cancellationToken)
    {
        var channel = await channels.GetByIdAsync(command.ChatChannelId, cancellationToken);
        if (channel is null)
        {
            return DomainErrors.ChatChannel.NotFound;
        }

        var sent = channel.SendMessage(command.SenderAccountId, command.Text, clock.UtcNow);
        if (sent.IsError)
        {
            return sent.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new SendMessageResult(sent.Value.Id);
    }
}

public sealed class MarkMessageAsReadHandler(
    IChatChannelRepository channels,
    IUnitOfWork unitOfWork,
    IClock clock) : ICommandHandler<MarkMessageAsRead, ErrorOr<Success>>
{
    public async ValueTask<ErrorOr<Success>> Handle(MarkMessageAsRead command, CancellationToken cancellationToken)
    {
        var channel = await channels.GetWithMessageAsync(command.ChatChannelId, command.MessageId, cancellationToken);
        if (channel is null)
        {
            return DomainErrors.ChatChannel.NotFound;
        }

        var result = channel.MarkMessageAsRead(command.MessageId, command.ReaderAccountId, clock.UtcNow);
        if (result.IsError)
        {
            return result.Errors;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return result;
    }
}
