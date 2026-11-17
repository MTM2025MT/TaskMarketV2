using ErrorOr;
using TaskMarket.Domain.Common;

namespace TaskMarket.Domain.Communication;

public sealed record ChatChannelCreated(
    Guid ChatChannelId,
    Guid TaskId,
    Guid CustomerAccountId,
    Guid ContractorProfileId,
    Guid ContractorAccountId) : DomainEvent;

public sealed record MessageSent(Guid ChatChannelId, Guid MessageId, Guid SenderAccountId) : DomainEvent;

public sealed record MessageRead(Guid ChatChannelId, Guid MessageId, Guid ReaderAccountId) : DomainEvent;

public sealed class ChatMessage : Entity<Guid>
{
    public Guid ChatChannelId { get; private set; }
    public Guid SenderAccountId { get; private set; }
    public string Text { get; private set; } = null!;
    public DateTime SentAtUtc { get; private set; }
    public DateTime? ReadAtUtc { get; private set; }

    private ChatMessage() { } // EF Core

    internal ChatMessage(Guid chatChannelId, Guid senderAccountId, string text, DateTime sentAtUtc)
    {
        Id = Guid.NewGuid();
        ChatChannelId = chatChannelId;
        SenderAccountId = senderAccountId;
        Text = text;
        SentAtUtc = sentAtUtc;
    }

    internal void MarkRead(DateTime nowUtc) => ReadAtUtc = nowUtc;
}

/// <summary>
/// Chat between the customer and the contractor of one task (rows 1.23 to 1.25).
/// One channel per customer-contractor-task; it is reused if it exists.
/// </summary>
public sealed class ChatChannel : AggregateRoot<Guid>
{
    public const int MaxMessageLength = 4000;

    private readonly List<ChatMessage> _messages = [];

    public Guid TaskId { get; private set; }
    public Guid CustomerAccountId { get; private set; }
    public Guid ContractorProfileId { get; private set; }
    public Guid ContractorAccountId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public IReadOnlyList<ChatMessage> Messages => _messages;

    private ChatChannel() { } // EF Core

    /// <summary>1.23 System OpenChatChannel -> ChatChannelCreated (the handler reuses an existing channel).</summary>
    public static ChatChannel Open(
        Guid taskId, Guid customerAccountId, Guid contractorProfileId, Guid contractorAccountId, DateTime nowUtc)
    {
        var channel = new ChatChannel
        {
            Id = Guid.NewGuid(),
            TaskId = taskId,
            CustomerAccountId = customerAccountId,
            ContractorProfileId = contractorProfileId,
            ContractorAccountId = contractorAccountId,
            CreatedAtUtc = nowUtc,
        };
        channel.AddDomainEvent(new ChatChannelCreated(channel.Id, taskId, customerAccountId, contractorProfileId,
            contractorAccountId)
        { OccurredOnUtc = nowUtc });
        return channel;
    }

    public bool IsParticipant(Guid accountId) => accountId == CustomerAccountId || accountId == ContractorAccountId;

    /// <summary>1.24 Customer or Contractor SendMessage -> MessageSent.</summary>
    public ErrorOr<ChatMessage> SendMessage(Guid senderAccountId, string text, DateTime nowUtc)
    {
        if (!IsParticipant(senderAccountId))
        {
            return DomainErrors.ChatChannel.NotParticipant;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return DomainErrors.ChatChannel.MessageRequired;
        }

        var trimmed = text.Trim();
        if (trimmed.Length > MaxMessageLength)
        {
            return DomainErrors.ChatChannel.MessageTooLong;
        }

        var message = new ChatMessage(Id, senderAccountId, trimmed, nowUtc);
        _messages.Add(message);
        AddDomainEvent(new MessageSent(Id, message.Id, senderAccountId) { OccurredOnUtc = nowUtc });
        return message;
    }

    /// <summary>
    /// 1.25 Customer or Contractor MarkMessageAsRead -> MessageRead. Only the recipient; already read does nothing (D-049).
    /// </summary>
    public ErrorOr<Success> MarkMessageAsRead(Guid messageId, Guid readerAccountId, DateTime nowUtc)
    {
        if (!IsParticipant(readerAccountId))
        {
            return DomainErrors.ChatChannel.NotParticipant;
        }

        var message = _messages.FirstOrDefault(m => m.Id == messageId);
        if (message is null)
        {
            return DomainErrors.ChatChannel.MessageNotFound;
        }

        if (message.SenderAccountId == readerAccountId)
        {
            return DomainErrors.ChatChannel.CannotReadOwnMessage;
        }

        if (message.ReadAtUtc is not null)
        {
            return Result.Success;
        }

        message.MarkRead(nowUtc);
        AddDomainEvent(new MessageRead(Id, messageId, readerAccountId) { OccurredOnUtc = nowUtc });
        return Result.Success;
    }
}
