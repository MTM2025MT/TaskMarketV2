using TaskMarket.Domain.Common;
using TaskMarket.Domain.Communication;

namespace TaskMarket.Domain.Tests.Communication;

/// <summary>Rows 1.23 to 1.25.</summary>
public class ChatChannelTests
{
    private static readonly DateTime Now = new(2026, 11, 17, 10, 0, 0, DateTimeKind.Utc);
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid ContractorId = Guid.NewGuid();

    private static ChatChannel Opened()
    {
        var channel = ChatChannel.Open(Guid.NewGuid(), CustomerId, Guid.NewGuid(), ContractorId, Now);
        channel.ClearDomainEvents();
        return channel;
    }

    // 1.23 System OpenChatChannel -> ChatChannelCreated
    [Fact]
    public void Given_nothing_When_OpenChatChannel_Then_ChatChannelCreated()
    {
        var taskId = Guid.NewGuid();

        var channel = ChatChannel.Open(taskId, CustomerId, Guid.NewGuid(), ContractorId, Now);

        var evt = channel.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<ChatChannelCreated>();
        evt.TaskId.ShouldBe(taskId);
        evt.CustomerAccountId.ShouldBe(CustomerId);
        evt.ContractorAccountId.ShouldBe(ContractorId);
    }

    // 1.24 Customer or Contractor SendMessage -> MessageSent
    [Fact]
    public void Given_channel_When_participant_SendMessage_Then_MessageSent()
    {
        var channel = Opened();

        var message = channel.SendMessage(ContractorId, "  Hello  ", Now).Value;

        var evt = channel.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<MessageSent>();
        evt.MessageId.ShouldBe(message.Id);
        evt.SenderAccountId.ShouldBe(ContractorId);
        message.Text.ShouldBe("Hello");
    }

    [Fact]
    public void Given_channel_When_outsider_or_empty_or_too_long_message_Then_error()
    {
        var channel = Opened();

        channel.SendMessage(Guid.NewGuid(), "Hi", Now).FirstError.ShouldBe(DomainErrors.ChatChannel.NotParticipant);
        channel.SendMessage(CustomerId, " ", Now).FirstError.ShouldBe(DomainErrors.ChatChannel.MessageRequired);
        channel.SendMessage(CustomerId, new string('x', ChatChannel.MaxMessageLength + 1), Now)
            .FirstError.ShouldBe(DomainErrors.ChatChannel.MessageTooLong);
        channel.DomainEvents.ShouldBeEmpty();
    }

    // 1.25 Customer or Contractor MarkMessageAsRead -> MessageRead
    [Fact]
    public void Given_unread_message_When_recipient_MarkMessageAsRead_Then_MessageRead()
    {
        var channel = Opened();
        var message = channel.SendMessage(CustomerId, "Hi", Now).Value;
        channel.ClearDomainEvents();

        channel.MarkMessageAsRead(message.Id, ContractorId, Now.AddMinutes(1)).IsError.ShouldBeFalse();

        channel.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<MessageRead>().ReaderAccountId.ShouldBe(ContractorId);
        message.ReadAtUtc.ShouldBe(Now.AddMinutes(1));
        channel.CreatedAtUtc.ShouldBe(Now);
        channel.UpdatedAtUtc.ShouldBe(Now.AddMinutes(1)); // D-058
    }

    [Fact]
    public void Given_read_message_When_MarkMessageAsRead_again_Then_nothing_happens()
    {
        var channel = Opened();
        var message = channel.SendMessage(CustomerId, "Hi", Now).Value;
        channel.MarkMessageAsRead(message.Id, ContractorId, Now);
        channel.ClearDomainEvents();

        channel.MarkMessageAsRead(message.Id, ContractorId, Now.AddHours(1)).IsError.ShouldBeFalse();

        channel.DomainEvents.ShouldBeEmpty();
        message.ReadAtUtc.ShouldBe(Now);
    }

    [Fact]
    public void Given_message_When_sender_or_outsider_marks_it_read_or_unknown_message_Then_error()
    {
        var channel = Opened();
        var message = channel.SendMessage(CustomerId, "Hi", Now).Value;

        channel.MarkMessageAsRead(message.Id, CustomerId, Now).FirstError.ShouldBe(DomainErrors.ChatChannel.CannotReadOwnMessage);
        channel.MarkMessageAsRead(message.Id, Guid.NewGuid(), Now).FirstError.ShouldBe(DomainErrors.ChatChannel.NotParticipant);
        channel.MarkMessageAsRead(Guid.NewGuid(), ContractorId, Now).FirstError.ShouldBe(DomainErrors.ChatChannel.MessageNotFound);
    }
}
