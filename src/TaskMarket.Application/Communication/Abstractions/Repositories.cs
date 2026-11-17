using TaskMarket.Domain.Communication;

namespace TaskMarket.Application.Communication.Abstractions;

public interface IChatChannelRepository
{
    /// <summary>Loads the channel without its messages (enough to send a message).</summary>
    Task<ChatChannel?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Loads the channel with one message (to mark it read).</summary>
    Task<ChatChannel?> GetWithMessageAsync(Guid id, Guid messageId, CancellationToken cancellationToken);

    /// <summary>One channel per customer-contractor-task.</summary>
    Task<ChatChannel?> FindAsync(Guid taskId, Guid customerAccountId, Guid contractorProfileId, CancellationToken cancellationToken);

    void Add(ChatChannel channel);
}
