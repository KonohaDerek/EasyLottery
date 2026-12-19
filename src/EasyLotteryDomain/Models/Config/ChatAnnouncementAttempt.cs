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
    /// One attempt per key: the further-advanced copy wins (pending &lt; sending &lt; unknown &lt; succeeded/failed) and
    /// the stored one wins a tie, so no copy can remove an attempt, move it back, or turn one terminal state into another.
    /// </summary>
    public static List<ChatAnnouncementAttempt> Merge(
        IEnumerable<ChatAnnouncementAttempt>? stored,
        IEnumerable<ChatAnnouncementAttempt>? incoming)
    {
        var merged = (stored ?? []).ToList();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < merged.Count; index++) positions.TryAdd(merged[index].IdempotencyKey, index);
        foreach (var attempt in incoming ?? [])
        {
            if (!positions.TryGetValue(attempt.IdempotencyKey, out var index))
            {
                positions.Add(attempt.IdempotencyKey, merged.Count);
                merged.Add(attempt);
            }
            else if (Rank(attempt.Status) > Rank(merged[index].Status))
                merged[index] = attempt;
        }
        return merged;
    }

    private static int Rank(string status) => status switch
    {
        ChatAnnouncementStatus.Pending => 0,
        ChatAnnouncementStatus.Sending => 1,
        ChatAnnouncementStatus.Unknown => 2,
        _ => 3
    };
}
