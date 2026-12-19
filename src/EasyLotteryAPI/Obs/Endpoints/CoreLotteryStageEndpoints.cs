using EasyLotteryApi.Security;
using EasyLotteryDomain.Models.Config;
using EasyLotteryInfrastructure.Settings;

namespace EasyLotteryApi.Obs.Endpoints;

internal static class CoreLotteryStageEndpoints
{
    private static readonly TimeSpan RemovalTimeout = TimeSpan.FromSeconds(5);

    public static void MapCoreLotteryStageEndpoints(this WebApplication app)
    {
        app.MapGet("/api/core-lottery/stage", async (HttpContext context, CoreLotteryStageRepository stages, ObsSessionAccess access) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            return Results.Ok(await stages.GetOrCreateAsync(context.RequestAborted));
        }).RequireRateLimiting("sensitive");

        app.MapPut("/api/core-lottery/stage/display", async (
            UpdateCoreLotteryStageDisplayRequest request, HttpContext context, CoreLotteryStageRepository stages,
            CoreLotteryStageBroadcaster broadcaster, ObsSessionAccess access) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            var prize = request.CurrentPrize?.Trim() ?? "";
            if (request.ParticipantCount is < 0 or > CoreLotteryStage.MaxCount
                || request.EntryCount is < 0 or > CoreLotteryStage.MaxCount
                || prize.Length > CoreLotteryStage.MaxPrizeLength)
                return Results.BadRequest(new { error = "參加人數、籤數或獎項名稱無效。" });
            return await PublishAsync(broadcaster, await stages.UpdateDisplayAsync(request.ParticipantCount, request.EntryCount, prize, context.RequestAborted));
        }).RequireRateLimiting("sensitive");

        app.MapPost("/api/core-lottery/stage/countdown", async (
            StartCoreLotteryCountdownRequest request, HttpContext context, CoreLotteryStageRepository stages,
            CoreLotteryStageBroadcaster broadcaster, ObsSessionAccess access) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            if (request.Seconds is < 1 or > CoreLotteryStage.MaxCountdownSeconds)
                return Results.BadRequest(new { error = $"倒數秒數必須介於 1 到 {CoreLotteryStage.MaxCountdownSeconds}。" });
            return await PublishAsync(broadcaster, await stages.StartCountdownAsync(request.Seconds, context.RequestAborted));
        }).RequireRateLimiting("sensitive");

        app.MapDelete("/api/core-lottery/stage/countdown", async (
            HttpContext context, CoreLotteryStageRepository stages, CoreLotteryStageBroadcaster broadcaster, ObsSessionAccess access) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            return await PublishAsync(broadcaster, await stages.CancelCountdownAsync(context.RequestAborted));
        }).RequireRateLimiting("sensitive");

        app.MapPost("/api/core-lottery/stage/new-round", async (
            HttpContext context, CoreLotteryStageRepository stages, CoreLotteryStageBroadcaster broadcaster, ObsSessionAccess access) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            return await PublishAsync(broadcaster, await stages.StartNewRoundAsync(context.RequestAborted));
        }).RequireRateLimiting("sensitive");

        app.MapPost("/api/core-lottery/stage/rotate", async (
            HttpContext context, CoreLotteryStageRepository stages, CoreLotteryStageBroadcaster broadcaster, ObsSessionAccess access) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            var current = await stages.RotateAsync(async previousStageId =>
            {
                // Not tied to RequestAborted: once the rotation is stored, old overlays must hear of it even if the admin page left.
                using var removal = new CancellationTokenSource(RemovalTimeout);
                await broadcaster.PublishRemovedAsync(previousStageId, removal.Token);
            }, context.RequestAborted);
            return await PublishAsync(broadcaster, current);
        }).RequireRateLimiting("sensitive");

        app.MapGet("/api/core-lottery/stage/{stageId:guid}", async (
            Guid stageId, HttpContext context, CoreLotteryStageRepository stages, ObsSessionAccess access) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireObs(context.Request, ObsResourceKind.CoreLottery, stageId.ToString(), ObsSessionScope.Read));
            if (denied is not null) return denied;
            var snapshot = await stages.FindAsync(stageId, context.RequestAborted);
            return snapshot is null ? Results.NotFound(new { error = "找不到核心抽獎 OBS 舞台。" }) : Results.Ok(snapshot);
        });
    }

    private static async Task<IResult> PublishAsync(CoreLotteryStageBroadcaster broadcaster, CoreLotteryStageSnapshot snapshot)
    {
        await broadcaster.PublishAsync(snapshot);
        return Results.Ok(snapshot);
    }
}

internal sealed record UpdateCoreLotteryStageDisplayRequest(int ParticipantCount, int EntryCount, string? CurrentPrize);
internal sealed record StartCoreLotteryCountdownRequest(int Seconds);
