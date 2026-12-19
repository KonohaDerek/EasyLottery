using EasyLotteryDomain.Models.Config;
using EasyLotteryDomain.Services;
using EasyLotteryInfrastructure.Storage;
using Microsoft.Extensions.Options;

namespace EasyLotteryInfrastructure.Settings;

public sealed record ChatAnnouncementAttemptDraft(Guid DrawId, string Platform, string DestinationId, string TemplateVersion, string Text)
{
    public string IdempotencyKey => ChatAnnouncementTemplate.IdempotencyKey(DrawId, Platform, DestinationId, TemplateVersion);
}

/// <summary>
/// Stores chat announcement attempts beside the core draw history. Every write runs inside one serialized storage
/// mutation (YAML storage gate, SQLite immediate transaction), so the idempotency key and the pending -> sending claim
/// hold across concurrent requests. Draw records are never touched here.
/// </summary>
public sealed class ChatAnnouncementAttemptRepository(
    IOptions<StorageProviderOptions> options,
    YamlActivityResultsDocumentRepository yamlResults,
    SqliteConfigStore sqliteStore,
    TimeProvider timeProvider)
{
    public Task<(ChatAnnouncementAttempt Attempt, bool IsNew)> GetOrCreatePendingAsync(
        ChatAnnouncementAttemptDraft draft,
        CancellationToken cancellationToken = default) =>
        MutateAsync(attempts =>
        {
            var key = draft.IdempotencyKey;
            var existing = attempts.FirstOrDefault(attempt => attempt.IdempotencyKey == key);
            if (existing is not null) return (existing, false);

            var now = timeProvider.GetUtcNow();
            var created = new ChatAnnouncementAttempt
            {
                AttemptId = Guid.NewGuid(),
                IdempotencyKey = key,
                DrawId = draft.DrawId,
                Platform = draft.Platform,
                DestinationId = draft.DestinationId,
                TemplateVersion = draft.TemplateVersion,
                Text = draft.Text,
                Status = ChatAnnouncementStatus.Pending,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };
            attempts.Add(created);
            return (created, true);
        }, cancellationToken);

    /// <summary>pending -> sending compare-and-set; only the caller that gets true may call the adapter.</summary>
    public async Task<bool> TryClaimAsync(Guid attemptId, CancellationToken cancellationToken = default) =>
        (await TransitionAsync(attemptId, ChatAnnouncementStatus.Sending, null, null, cancellationToken)).Applied;

    /// <summary>Applies a result if the state machine allows it and returns the stored attempt either way.</summary>
    public async Task<ChatAnnouncementAttempt?> CompleteAsync(
        Guid attemptId,
        string status,
        string? reasonCode,
        string? providerMessageId,
        CancellationToken cancellationToken = default)
    {
        if (status is not (ChatAnnouncementStatus.Succeeded or ChatAnnouncementStatus.Failed or ChatAnnouncementStatus.Unknown))
            throw new ArgumentException("公告結果狀態無效。", nameof(status));
        return (await TransitionAsync(attemptId, status, reasonCode, providerMessageId, cancellationToken)).Attempt;
    }

    public async Task<IReadOnlyList<ChatAnnouncementAttempt>> ListForDrawAsync(Guid drawId, CancellationToken cancellationToken = default) =>
        (await LoadAsync(cancellationToken))
            .Where(attempt => attempt.DrawId == drawId)
            .OrderByDescending(attempt => attempt.CreatedAtUtc)
            .ThenByDescending(attempt => attempt.AttemptId)
            .ToList();

    public async Task<ChatAnnouncementAttempt?> FindAsync(Guid attemptId, CancellationToken cancellationToken = default) =>
        (await LoadAsync(cancellationToken)).FirstOrDefault(attempt => attempt.AttemptId == attemptId);

    private Task<(ChatAnnouncementAttempt? Attempt, bool Applied)> TransitionAsync(
        Guid attemptId,
        string status,
        string? reasonCode,
        string? providerMessageId,
        CancellationToken cancellationToken) =>
        MutateAsync<(ChatAnnouncementAttempt?, bool)>(attempts =>
        {
            var attempt = attempts.FirstOrDefault(item => item.AttemptId == attemptId);
            if (attempt is null || !ChatAnnouncementStatus.CanTransition(attempt.Status, status)) return (attempt, false);
            // unknown -> unknown is an unresolved reconciliation; keep the original cause (timeout, adapter_error) visible.
            if (attempt.Status == ChatAnnouncementStatus.Unknown && status == ChatAnnouncementStatus.Unknown)
                attempt.ReconcileReasonCode = reasonCode;
            else
            {
                attempt.ReasonCode = reasonCode;
                attempt.ReconcileReasonCode = null;
            }
            attempt.Status = status;
            attempt.ProviderMessageId = providerMessageId ?? attempt.ProviderMessageId;
            attempt.UpdatedAtUtc = timeProvider.GetUtcNow();
            return (attempt, true);
        }, cancellationToken);

    private Task<T> MutateAsync<T>(Func<List<ChatAnnouncementAttempt>, T> mutation, CancellationToken cancellationToken) =>
        options.Value.NormalizedProvider == "sqlite"
            ? sqliteStore.MutateSettingsAsync(document => mutation(document.ChatAnnouncementAttempts ??= []), cancellationToken)
            : yamlResults.MutateAsync(document => mutation(document.ChatAnnouncementAttempts ??= []), cancellationToken);

    private async Task<List<ChatAnnouncementAttempt>> LoadAsync(CancellationToken cancellationToken) =>
        options.Value.NormalizedProvider == "sqlite"
            ? (await sqliteStore.LoadAsync(cancellationToken)).ChatAnnouncementAttempts ?? []
            : (await yamlResults.ReadAsync(cancellationToken)).ChatAnnouncementAttempts ?? [];
}
