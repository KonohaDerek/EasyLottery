namespace EasyLotteryApi.Activities.LotteryDraws.ChatAnnouncements;

/// <summary>What an adapter receives: the confirmed text and destination, plus the key it may use to deduplicate.</summary>
public sealed record ChatAnnouncementMessage(Guid AttemptId, string IdempotencyKey, string Platform, string DestinationId, string Text);

/// <summary>A definite provider answer. Anything else (timeout, exception, null reconcile) means the outcome is unknown.</summary>
public abstract record ChatAnnouncementDeliveryResult
{
    private ChatAnnouncementDeliveryResult() { }

    public sealed record Delivered(string ProviderMessageId) : ChatAnnouncementDeliveryResult;

    public sealed record Rejected(string Code) : ChatAnnouncementDeliveryResult;
}

/// <summary>Outbound port for one chat platform. Registering an adapter is what makes a platform sendable.</summary>
public interface IChatAnnouncementAdapter
{
    string Platform { get; }

    bool CanSend(string destinationId);

    Task<ChatAnnouncementDeliveryResult> SendAsync(ChatAnnouncementMessage message, CancellationToken cancellationToken);

    /// <summary>Returns null when the provider still cannot say whether the message was delivered.</summary>
    Task<ChatAnnouncementDeliveryResult?> ReconcileAsync(ChatAnnouncementMessage message, CancellationToken cancellationToken);
}
