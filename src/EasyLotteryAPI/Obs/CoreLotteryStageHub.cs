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

    public CoreLotteryStageHub(ObsSessionTokenService tokens, CoreLotteryStageRepository stages)
    {
        _tokens = tokens;
        _stages = stages;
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
        Context.Items[MembershipKey] = new StageMembership(group, WatchToken(sessionToken));
        await Clients.Caller.SendAsync(StateChangedEvent, await _stages.FindAsync(stageId, Context.ConnectionAborted));
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        if (Context.Items.TryGetValue(MembershipKey, out var value) && value is StageMembership membership) membership.Dispose();
        return base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Group pushes carry no token, so a credential that expires or is revoked must lose the connection, not just
    /// future joins. Revocation is noticed within <see cref="RevalidationInterval"/>.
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

    private sealed class StageMembership(string group, CancellationTokenSource expiry) : IDisposable
    {
        public string Group { get; } = group;

        public void Dispose()
        {
            expiry.Cancel();
            expiry.Dispose();
        }
    }
}

public static class CoreLotteryStageGroups
{
    public static string For(Guid stageId) => $"core-lottery-stage:{stageId:N}";
}

public sealed class CoreLotteryStageBroadcaster(IHubContext<CoreLotteryStageHub> hub, ILogger<CoreLotteryStageBroadcaster> logger)
{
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

    /// <summary>Tells overlays still joined to a rotated-away stage that it no longer exists.</summary>
    public Task PublishRemovedAsync(Guid stageId, CancellationToken cancellationToken = default) =>
        hub.Clients.Group(CoreLotteryStageGroups.For(stageId))
            .SendAsync(CoreLotteryStageHub.StateChangedEvent, null, cancellationToken);
}
