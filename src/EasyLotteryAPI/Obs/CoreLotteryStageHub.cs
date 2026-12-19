using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using EasyLotteryApi.Security;
using EasyLotteryInfrastructure.Settings;
using Microsoft.AspNetCore.SignalR;

namespace EasyLotteryApi.Obs;

public sealed class CoreLotteryStageHub : Hub
{
    public const string StateChangedEvent = "CoreLotteryStageChanged";
    public const string InvalidTokenMessage = "核心抽獎 OBS 憑證無效。";
    private static readonly object MembershipKey = new();
    private static readonly TimeSpan RevalidationInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MinimumRecheck = TimeSpan.FromMilliseconds(200);
    private readonly ObsSessionTokenService _tokens;
    private readonly CoreLotteryStageRepository _stages;
    private readonly CoreLotteryStageSubscriptions _subscriptions;

    public CoreLotteryStageHub(ObsSessionTokenService tokens, CoreLotteryStageRepository stages, CoreLotteryStageSubscriptions subscriptions)
    {
        _tokens = tokens;
        _stages = stages;
        _subscriptions = subscriptions;
    }

    public async Task JoinStage(Guid stageId, string sessionToken)
    {
        var principal = _tokens.Validate(sessionToken);
        if (principal is null || !ObsSessionTokenService.CanAccessObs(principal, ObsResourceKind.CoreLottery, stageId.ToString(), ObsSessionScope.Read))
            throw new HubException(InvalidTokenMessage);
        var group = CoreLotteryStageGroups.For(stageId);
        // A rejoin (fresh token or another stage) replaces the earlier membership and its token watch.
        if (Context.Items.TryGetValue(MembershipKey, out var value) && value is StageMembership previous)
        {
            previous.Dispose();
            if (previous.Group != group) await Groups.RemoveFromGroupAsync(Context.ConnectionId, previous.Group);
        }
        await Groups.AddToGroupAsync(Context.ConnectionId, group);
        var membership = new StageMembership(Context, group, principal.FindFirst(JwtRegisteredClaimNames.Jti)?.Value ?? "", WatchToken(sessionToken), _subscriptions);
        Context.Items[MembershipKey] = membership;
        // A revocation that landed after the first check swept the registry before this membership joined it.
        if (_tokens.Validate(sessionToken) is null)
        {
            Context.Items.Remove(MembershipKey);
            membership.Dispose();
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, group);
            throw new HubException(InvalidTokenMessage);
        }
        await Clients.Caller.SendAsync(StateChangedEvent, await _stages.FindAsync(stageId, Context.ConnectionAborted));
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.TryGetValue(MembershipKey, out var value) && value is StageMembership membership) membership.Dispose();
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Group pushes carry no token, so an expired credential must lose the connection, not just future joins.
    /// Revocation removes the connection at once through <see cref="CoreLotteryStageSubscriptions"/>; this periodic
    /// check is the backstop.
    /// </summary>
    private CancellationTokenSource WatchToken(string sessionToken)
    {
        var context = Context;
        var tokens = _tokens;
        var watch = CancellationTokenSource.CreateLinkedTokenSource(context.ConnectionAborted);
        var stopped = watch.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (tokens.Validate(sessionToken) is { } principal
                    && long.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Exp)?.Value, out var expiresAt))
                {
                    var remaining = DateTimeOffset.FromUnixTimeSeconds(expiresAt) - DateTimeOffset.UtcNow;
                    var delay = remaining < RevalidationInterval ? remaining : RevalidationInterval;
                    await Task.Delay(delay < MinimumRecheck ? MinimumRecheck : delay, stopped);
                }
                context.Abort();
            }
            catch (OperationCanceledException)
            {
                // Rejoined or disconnected; the newer membership watches its own token.
            }
        }, CancellationToken.None);
        return watch;
    }

    internal sealed class StageMembership : IDisposable
    {
        private readonly CancellationTokenSource _expiry;
        private readonly CoreLotteryStageSubscriptions _subscriptions;

        public StageMembership(HubCallerContext context, string group, string tokenId, CancellationTokenSource expiry, CoreLotteryStageSubscriptions subscriptions)
        {
            Context = context;
            Group = group;
            TokenId = tokenId;
            _expiry = expiry;
            _subscriptions = subscriptions;
            subscriptions.Add(this);
        }

        public HubCallerContext Context { get; }
        public string Group { get; }
        public string TokenId { get; }

        public void Dispose()
        {
            _subscriptions.Remove(this);
            _expiry.Cancel();
            _expiry.Dispose();
        }
    }
}

/// <summary>Stage connections by the token id they joined with, so revoking a token stops its pushes before the revoke returns.</summary>
public sealed class CoreLotteryStageSubscriptions(IHubContext<CoreLotteryStageHub> hub)
{
    private readonly ConcurrentDictionary<CoreLotteryStageHub.StageMembership, byte> _memberships = new();

    internal void Add(CoreLotteryStageHub.StageMembership membership) => _memberships.TryAdd(membership, 0);

    internal void Remove(CoreLotteryStageHub.StageMembership membership) => _memberships.TryRemove(membership, out _);

    public async Task RevokeAsync(string tokenId)
    {
        foreach (var membership in _memberships.Keys.Where(membership => membership.TokenId == tokenId))
        {
            await hub.Groups.RemoveFromGroupAsync(membership.Context.ConnectionId, membership.Group);
            membership.Context.Abort();
        }
    }
}

public static class CoreLotteryStageGroups
{
    public static string For(Guid stageId) => $"core-lottery-stage:{stageId:N}";
}

public sealed class CoreLotteryStageBroadcaster(IHubContext<CoreLotteryStageHub> hub, ILogger<CoreLotteryStageBroadcaster> logger)
{
    private static readonly TimeSpan RemovalTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// For a stage update that follows a write already done elsewhere (a draw, an import): a stage failure must not turn
    /// that response into an unknown outcome, and overlays still derive results from the records on their next snapshot.
    /// </summary>
    public async Task TryPublishAsync(Func<Task<CoreLotteryStageSnapshot?>> update)
    {
        try
        {
            if (await update() is { } snapshot) await PublishAsync(snapshot);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "核心抽獎資料已保存，但 OBS 舞台更新失敗。");
        }
    }

    public Task PublishAsync(CoreLotteryStageSnapshot snapshot, CancellationToken cancellationToken = default) =>
        hub.Clients.Group(CoreLotteryStageGroups.For(snapshot.StageId))
            .SendAsync(CoreLotteryStageHub.StateChangedEvent, snapshot, cancellationToken);

    /// <summary>
    /// Tells overlays still joined to a rotated-away stage that it no longer exists. The rotation is already stored, so
    /// this is not tied to the admin request, and a failed or slow send is logged rather than failing the rotation.
    /// </summary>
    public async Task TryPublishRemovedAsync(Guid stageId)
    {
        using var timeout = new CancellationTokenSource(RemovalTimeout);
        try
        {
            await hub.Clients.Group(CoreLotteryStageGroups.For(stageId))
                .SendAsync(CoreLotteryStageHub.StateChangedEvent, null, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "OBS 舞台已輪替，但通知舊連線失敗。");
        }
    }
}
