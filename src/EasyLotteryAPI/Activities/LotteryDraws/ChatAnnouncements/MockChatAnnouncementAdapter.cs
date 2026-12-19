using System.Collections.Concurrent;

namespace EasyLotteryApi.Activities.LotteryDraws.ChatAnnouncements;

/// <summary>
/// Development-only stand-in that never leaves the process. "[mock:fail]" is rejected; "[mock:timeout]" is recorded as
/// delivered but never answers, so the attempt goes unknown and reconciliation finds it.
/// </summary>
public sealed class MockChatAnnouncementAdapter : IChatAnnouncementAdapter
{
    public const string PlatformName = "Mock";
    public const string DestinationId = "mock-room";

    private readonly ConcurrentDictionary<string, string> _delivered = new(StringComparer.Ordinal);

    public string Platform => PlatformName;

    public bool CanSend(string destinationId) => destinationId == DestinationId;

    public async Task<ChatAnnouncementDeliveryResult> SendAsync(ChatAnnouncementMessage message, CancellationToken cancellationToken)
    {
        if (message.Text.Contains("[mock:fail]", StringComparison.Ordinal))
            return new ChatAnnouncementDeliveryResult.Rejected("mock_rejected");

        var providerMessageId = _delivered.GetOrAdd(message.IdempotencyKey, _ => $"mock-{Guid.NewGuid():N}");
        if (message.Text.Contains("[mock:timeout]", StringComparison.Ordinal))
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return new ChatAnnouncementDeliveryResult.Delivered(providerMessageId);
    }

    public Task<ChatAnnouncementDeliveryResult?> ReconcileAsync(ChatAnnouncementMessage message, CancellationToken cancellationToken) =>
        Task.FromResult<ChatAnnouncementDeliveryResult?>(_delivered.TryGetValue(message.IdempotencyKey, out var providerMessageId)
            ? new ChatAnnouncementDeliveryResult.Delivered(providerMessageId)
            : null);
}
