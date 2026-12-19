using System.Security.Cryptography;
using EasyLotteryApi.Interactions;
using EasyLotteryApi.Shop;
using EasyLotteryApplication.Settings;
using EasyLotteryDomain.Models.Config;
using EasyLotteryDomain.Services;
using EasyLotteryInfrastructure.Settings;
using EasyLotteryInfrastructure.Shop;
using EasyLotteryInfrastructure.Storage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace EasyLotteryApi.Activities.LotteryDraws.ChatAnnouncements;

public sealed record ChatAnnouncementDestination(string Platform, string DestinationId, int MaxLength, bool AllowsLineBreaks, string? BlockReason);

/// <summary>Everything a preview shows and a send needs, read from storage without writing anything.</summary>
public sealed record PreparedChatAnnouncement(
    CoreLotteryDrawRecord Record,
    ChatAnnouncementPlatformLimit Limit,
    string DestinationId,
    ChatAnnouncementRendering Rendering,
    string IdempotencyKey,
    string? BlockReason,
    ChatAnnouncementAttempt? ExistingAttempt)
{
    public string PreviewDigest => ChatAnnouncementTemplate.PreviewDigest(
        Record.DrawId, Limit.Platform, DestinationId, Rendering.TemplateVersion, Rendering.Text);
}

/// <param name="Claimed">True only for the request that moved the attempt to sending and called the adapter.</param>
/// <param name="ConflictReason">Set when the stored pending attempt cannot be sent for this request; the adapter was not called.</param>
public sealed record ChatAnnouncementSendResult(ChatAnnouncementAttempt Attempt, bool Claimed, string? ConflictReason = null);

/// <summary>Turns a saved core draw into a tracked chat announcement. Only an explicit host send reaches an adapter.</summary>
public sealed class ChatAnnouncementService(
    CoreLotteryDrawHistoryRepository draws,
    ChatAnnouncementAttemptRepository attempts,
    PlatformConnectionService connections,
    IInteractionsYamlDocumentRepository interactions,
    IEasyLotteryConfigRepository settings,
    SqliteHubLinkRepository hubLinks,
    IDataProtectionProvider dataProtection,
    IOptions<StorageProviderOptions> storageOptions,
    IEnumerable<IChatAnnouncementAdapter> adapters,
    IConfiguration configuration,
    TimeProvider timeProvider,
    ILogger<ChatAnnouncementService> logger)
{
    private readonly IReadOnlyDictionary<string, IChatAnnouncementAdapter> _adapters = adapters
        .ToDictionary(adapter => adapter.Platform, StringComparer.Ordinal);

    private TimeSpan SendTimeout => configuration.GetValue<double?>("ChatAnnouncements:SendTimeoutSeconds") is { } seconds && seconds > 0
        ? TimeSpan.FromSeconds(seconds)
        : TimeSpan.FromSeconds(10);

    // The claim is written before the adapter's timeout starts, so the original call can still answer a little after
    // SendTimeout measured from UpdatedAtUtc. Reconciling inside that window could record a delivered message as failed.
    private TimeSpan ReconcileGrace => configuration.GetValue<double?>("ChatAnnouncements:ReconcileGraceSeconds") is { } seconds && seconds >= 0
        ? TimeSpan.FromSeconds(seconds)
        : TimeSpan.FromSeconds(2);

    public async Task<IReadOnlyList<ChatAnnouncementDestination>> ListDestinationsAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await connections.ListAsync(cancellationToken);
        var destinations = snapshot.Connections
            .Select(connection => (Platform: connection.Platform, DestinationId: connection.ChannelScope))
            .ToList();
        if (_adapters.ContainsKey(MockChatAnnouncementAdapter.PlatformName))
            destinations.Add((MockChatAnnouncementAdapter.PlatformName, MockChatAnnouncementAdapter.DestinationId));

        return destinations.Select(destination =>
        {
            var limit = ChatAnnouncementTemplate.FindPlatform(destination.Platform)!;
            return new ChatAnnouncementDestination(limit.Platform, destination.DestinationId, limit.MaxLength, limit.AllowsLineBreaks,
                BlockReason(limit.Platform, destination.DestinationId, snapshot));
        }).ToList();
    }

    /// <returns>Null when the draw has not been saved.</returns>
    public async Task<PreparedChatAnnouncement?> PrepareAsync(
        Guid drawId,
        ChatAnnouncementPlatformLimit limit,
        string destinationId,
        string template,
        CancellationToken cancellationToken = default)
    {
        var record = await draws.FindAsync(drawId, cancellationToken);
        if (record is null) return null;

        var rendering = ChatAnnouncementTemplate.Render(template, record, limit, await ConfiguredCredentialsAsync(cancellationToken));
        var key = ChatAnnouncementTemplate.IdempotencyKey(drawId, limit.Platform, destinationId, rendering.TemplateVersion);
        var existing = (await attempts.ListForDrawAsync(drawId, cancellationToken)).FirstOrDefault(attempt => attempt.IdempotencyKey == key);
        var blockReason = BlockReason(limit.Platform, destinationId, await connections.ListAsync(cancellationToken));
        return new PreparedChatAnnouncement(record, limit, destinationId, rendering, key, blockReason, existing);
    }

    /// <summary>
    /// Creates or reuses the attempt for this key and calls the adapter only if this request wins the pending -> sending
    /// claim. Every write after the claim ignores the client connection so a closed tab cannot strand the attempt.
    /// </summary>
    public async Task<ChatAnnouncementSendResult> SendAsync(PreparedChatAnnouncement prepared)
    {
        var draft = new ChatAnnouncementAttemptDraft(prepared.Record.DrawId, prepared.Limit.Platform, prepared.DestinationId,
            prepared.Rendering.TemplateVersion, prepared.Rendering.Text);
        var (attempt, _) = await attempts.GetOrCreatePendingAsync(draft, CancellationToken.None);
        // The stored text is what reaches the platform, so a pending attempt left by an earlier request is only sent
        // when it is exactly the text this request rendered, checked and the host previewed.
        if (attempt.Status == ChatAnnouncementStatus.Pending && attempt.Text != prepared.Rendering.Text)
            return new ChatAnnouncementSendResult(attempt, Claimed: false, ConflictReason: "pending_text_mismatch");
        if (!await attempts.TryClaimAsync(attempt.AttemptId, CancellationToken.None))
            return new ChatAnnouncementSendResult(await attempts.FindAsync(attempt.AttemptId, CancellationToken.None) ?? attempt, Claimed: false);

        Log(attempt, ChatAnnouncementStatus.Sending, null);
        var adapter = _adapters[attempt.Platform];
        var (result, failure) = await CallAdapterAsync(attempt, async token => await adapter.SendAsync(Message(attempt), token));
        return new ChatAnnouncementSendResult(await CompleteAsync(attempt, result, failure ?? "adapter_error"), Claimed: true);
    }

    /// <summary>
    /// A sending attempt younger than the send timeout plus a grace period may still get its adapter answer;
    /// reconciling it now could race that answer. Older ones were stranded by a crash and can be reconciled.
    /// </summary>
    public bool IsStillSending(ChatAnnouncementAttempt attempt) =>
        attempt.Status == ChatAnnouncementStatus.Sending && timeProvider.GetUtcNow() - attempt.UpdatedAtUtc < SendTimeout + ReconcileGrace;

    /// <returns>Null when no adapter is registered for the attempt's platform.</returns>
    public async Task<ChatAnnouncementAttempt?> ReconcileAsync(ChatAnnouncementAttempt attempt)
    {
        if (!_adapters.TryGetValue(attempt.Platform, out var adapter)) return null;

        var (result, _) = await CallAdapterAsync(attempt, token => adapter.ReconcileAsync(Message(attempt), token));
        return await CompleteAsync(attempt, result, "reconcile_unresolved");
    }

    /// <summary>Delivered -> succeeded, Rejected -> failed with its code, no answer -> unknown with the given reason.</summary>
    private async Task<ChatAnnouncementAttempt> CompleteAsync(ChatAnnouncementAttempt attempt, ChatAnnouncementDeliveryResult? result, string unknownReason)
    {
        var (status, reasonCode, providerMessageId) = result switch
        {
            ChatAnnouncementDeliveryResult.Delivered delivered => (ChatAnnouncementStatus.Succeeded, (string?)null, delivered.ProviderMessageId),
            ChatAnnouncementDeliveryResult.Rejected rejected => (ChatAnnouncementStatus.Failed, rejected.Code, null),
            _ => (ChatAnnouncementStatus.Unknown, unknownReason, (string?)null)
        };
        var completed = await attempts.CompleteAsync(attempt.AttemptId, status, reasonCode, providerMessageId, CancellationToken.None) ?? attempt;
        Log(completed, completed.Status, completed.ReasonCode);
        return completed;
    }

    /// <summary>Every API key, token, password and signing secret the app reads, wherever it is configured.</summary>
    private async Task<IReadOnlyList<string>> ConfiguredCredentialsAsync(CancellationToken cancellationToken)
    {
        var credentials = new List<string?>
        {
            configuration["YouTubeApi:ApiKey"],
            configuration["Interactions:Twitch:ClientSecret"],
            configuration["Security:AdminToken:SigningKey"]
        };
        credentials.AddRange((await interactions.ReadAsync(cancellationToken)).PlatformConnections
            .SelectMany(connection => new[] { connection.ApiKey, connection.AccessToken }));

        var system = (await settings.ReadAsync(cancellationToken)).SystemSettings;
        credentials.AddRange([system.YouTube.ApiKey, system.OpenAIKey, system.MailDelivery.SmtpPassword]);
        var donation = system.DonationIntegration;
        foreach (var provider in new[] { donation.Ecpay, donation.NewebPay, donation.OenTw, donation.TwitchBits }.OfType<DonationProviderSettings>())
        {
            credentials.AddRange([provider.ApiKey, provider.SecretKey, provider.AccessToken]);
            foreach (var connection in new[] { provider.Testing, provider.Production }.OfType<DonationProviderConnectionSettings>())
                credentials.AddRange([connection.ApiKey, connection.SecretKey, connection.AccessToken]);
        }

        if (storageOptions.Value.NormalizedProvider == "sqlite" && await hubLinks.ReadAsync(cancellationToken) is { } hubLink)
        {
            try
            {
                credentials.Add(dataProtection.CreateProtector(HubLinkSettingsService.SecretProtectorPurpose).Unprotect(hubLink.EncryptedSecret));
            }
            catch (CryptographicException)
            {
                // An unreadable secret is one the app cannot use either.
            }
        }

        return credentials.OfType<string>().Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
    }

    /// <summary>Checked in contract order; the first failing reason wins.</summary>
    private string? BlockReason(string platform, string destinationId, PlatformConnectionsSnapshot snapshot)
    {
        if (!_adapters.TryGetValue(platform, out var adapter)) return "adapter_not_implemented";
        if (platform == MockChatAnnouncementAdapter.PlatformName)
        {
            if (destinationId != MockChatAnnouncementAdapter.DestinationId) return "destination_missing";
        }
        else
        {
            var connection = snapshot.Connections.FirstOrDefault(item => item.Platform == platform);
            if (connection is null || string.IsNullOrWhiteSpace(connection.ChannelScope) || connection.ChannelScope != destinationId)
                return "destination_missing";
            if (connection.State != "connected") return "connection_not_verified";
        }
        return adapter.CanSend(destinationId) ? null : "permission_missing";
    }

    /// <summary>Runs one adapter call under its own timeout; a timeout or exception yields no result and a reason code.</summary>
    private async Task<(ChatAnnouncementDeliveryResult? Result, string? Failure)> CallAdapterAsync(
        ChatAnnouncementAttempt attempt,
        Func<CancellationToken, Task<ChatAnnouncementDeliveryResult?>> call)
    {
        using var timeout = new CancellationTokenSource(SendTimeout);
        try
        {
            return (await call(timeout.Token).WaitAsync(timeout.Token), null);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return (null, "timeout");
        }
        catch (Exception exception)
        {
            logger.LogWarning("Chat announcement adapter threw {ExceptionType}. AttemptId={AttemptId} Platform={Platform}",
                exception.GetType().Name, attempt.AttemptId, attempt.Platform);
            return (null, "adapter_error");
        }
    }

    private static ChatAnnouncementMessage Message(ChatAnnouncementAttempt attempt) =>
        new(attempt.AttemptId, attempt.IdempotencyKey, attempt.Platform, attempt.DestinationId, attempt.Text);

    private void Log(ChatAnnouncementAttempt attempt, string status, string? reasonCode) =>
        logger.LogInformation("Chat announcement AttemptId={AttemptId} Platform={Platform} Status={Status} ReasonCode={ReasonCode}",
            attempt.AttemptId, attempt.Platform, status, reasonCode);
}
