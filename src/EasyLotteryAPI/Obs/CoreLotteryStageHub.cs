using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using EasyLotteryApi.Security;
using EasyLotteryInfrastructure.Settings;
using Microsoft.AspNetCore.SignalR;

namespace EasyLotteryApi.Obs;

public sealed class CoreLotteryStageHub : Hub
{
    public const string StateChangedEvent = "CoreLotteryStageChanged";
    public const string InvalidTokenMessage = "核心抽獎 OBS 憑證無效。";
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
        if (principal is null || !_tokens.CanAccessObs(sessionToken, ObsResourceKind.CoreLottery, stageId.ToString(), ObsSessionScope.Read))
            throw new HubException(InvalidTokenMessage);
        await Groups.AddToGroupAsync(Context.ConnectionId, CoreLotteryStageGroups.For(stageId));
        AbortAtExpiry(principal);
        await Clients.Caller.SendAsync(StateChangedEvent, await _stages.FindAsync(stageId, Context.ConnectionAborted));
    }

    /// <summary>Group pushes carry no token, so an expired credential must lose the connection, not just future joins.</summary>
    private void AbortAtExpiry(ClaimsPrincipal principal)
    {
        var context = Context;
        if (!long.TryParse(principal.FindFirst(JwtRegisteredClaimNames.Exp)?.Value, out var expiresAt))
        {
            context.Abort();
            return;
        }

        var remaining = DateTimeOffset.FromUnixTimeSeconds(expiresAt) - DateTimeOffset.UtcNow;
        var delay = TimeSpan.FromMilliseconds(Math.Clamp(remaining.TotalMilliseconds, 0, int.MaxValue));
        _ = Task.Delay(delay, context.ConnectionAborted)
            .ContinueWith(task => { if (!task.IsCanceled) context.Abort(); }, TaskScheduler.Default);
    }
}

public static class CoreLotteryStageGroups
{
    public static string For(Guid stageId) => $"core-lottery-stage:{stageId:N}";
}

public sealed class CoreLotteryStageBroadcaster(IHubContext<CoreLotteryStageHub> hub)
{
    public Task PublishAsync(CoreLotteryStageSnapshot snapshot, CancellationToken cancellationToken = default) =>
        hub.Clients.Group(CoreLotteryStageGroups.For(snapshot.StageId))
            .SendAsync(CoreLotteryStageHub.StateChangedEvent, snapshot, cancellationToken);

    /// <summary>Tells overlays still joined to a rotated-away stage that it no longer exists.</summary>
    public Task PublishRemovedAsync(Guid stageId, CancellationToken cancellationToken = default) =>
        hub.Clients.Group(CoreLotteryStageGroups.For(stageId))
            .SendAsync(CoreLotteryStageHub.StateChangedEvent, null, cancellationToken);
}
