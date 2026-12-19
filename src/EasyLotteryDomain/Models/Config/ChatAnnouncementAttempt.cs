namespace EasyLotteryDomain.Models.Config;

/// <summary>
/// One host-confirmed chat announcement of a saved core draw. Holds only the confirmed text and destination;
/// never credentials, external account IDs or interaction sources.
/// </summary>
public sealed class ChatAnnouncementAttempt
{
    public Guid AttemptId { get; set; }
    /// <summary>"{DrawId:D}:{Platform}:{DestinationId}:{TemplateVersion}"; at most one attempt per key.</summary>
    public string IdempotencyKey { get; set; } = "";
    public Guid DrawId { get; set; }
    public string Platform { get; set; } = "";
    public string DestinationId { get; set; } = "";
    public string TemplateVersion { get; set; } = "";
    public string Text { get; set; } = "";
    public string Status { get; set; } = ChatAnnouncementStatus.Pending;
    public string? ReasonCode { get; set; }
    /// <summary>Why the last reconciliation could not settle an unknown attempt; ReasonCode keeps the original cause.</summary>
    public string? ReconcileReasonCode { get; set; }
    public string? ProviderMessageId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
}

/// <summary>Delivery states, persisted and serialized as these lowercase strings.</summary>
public static class ChatAnnouncementStatus
{
    public const string Pending = "pending";
    public const string Sending = "sending";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Unknown = "unknown";

    // pending is only ever created; only the request that wins pending -> sending calls the adapter.
    // sending/unknown leave through the adapter result or reconciliation; succeeded and failed are terminal.
    private static readonly HashSet<(string From, string To)> Transitions =
    [
        (Pending, Sending),
        (Sending, Succeeded),
        (Sending, Failed),
        (Sending, Unknown),
        (Unknown, Succeeded),
        (Unknown, Failed),
        (Unknown, Unknown)
    ];

    public static bool CanTransition(string from, string to) => Transitions.Contains((from, to));

    public static bool CanReconcile(string status) => status is Sending or Unknown;
}

/// <summary>Joins attempt lists from two copies of the results document, such as an import or a restored backup.</summary>
public static class ChatAnnouncementAttemptHistory
{
    /// <summary>
    /// Every stored attempt survives unchanged; an incoming one is added only under a key the store does not hold yet,
    /// so no copy can remove an attempt or move it back to an earlier state.
    /// </summary>
    public static List<ChatAnnouncementAttempt> Merge(
        IEnumerable<ChatAnnouncementAttempt>? stored,
        IEnumerable<ChatAnnouncementAttempt>? incoming)
    {
        var merged = (stored ?? []).ToList();
        var keys = merged.Select(attempt => attempt.IdempotencyKey).ToHashSet(StringComparer.Ordinal);
        merged.AddRange((incoming ?? []).Where(attempt => keys.Add(attempt.IdempotencyKey)));
        return merged;
    }
}
