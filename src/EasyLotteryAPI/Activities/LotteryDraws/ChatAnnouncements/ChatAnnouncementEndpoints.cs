using EasyLotteryApi.Security;
using EasyLotteryDomain.Models.Config;
using EasyLotteryDomain.Services;
using EasyLotteryInfrastructure.Settings;
using Results = Microsoft.AspNetCore.Http.Results;

namespace EasyLotteryApi.Activities.LotteryDraws.ChatAnnouncements;

internal static class ChatAnnouncementEndpoints
{
    private const int MaxTemplateLength = 4000;
    private const int MaxDestinationIdLength = 200;
    private static readonly object DrawNotFound = new { error = "尚未找到此抽獎紀錄。" };

    public static void MapChatAnnouncementEndpoints(this WebApplication app)
    {
        app.MapGet("/api/chat-announcements/destinations", async (
            HttpContext context,
            ChatAnnouncementService service,
            ObsSessionAccess sessionAccess) =>
        {
            var denied = ObsSessionAccess.DeniedResult(sessionAccess.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            var destinations = await service.ListDestinationsAsync(context.RequestAborted);
            return Results.Ok(new ChatAnnouncementDestinationsResponse(destinations, ChatAnnouncementTemplate.Variables, ChatAnnouncementTemplate.DefaultTemplate));
        }).RequireRateLimiting("sensitive");

        app.MapPost("/api/lottery-draw-records/{drawId:guid}/announcements/preview", async (
            Guid drawId,
            ChatAnnouncementRequest request,
            HttpContext context,
            ChatAnnouncementService service,
            ObsSessionAccess sessionAccess) =>
        {
            var denied = ObsSessionAccess.DeniedResult(sessionAccess.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            if (Validate(request) is not { } limit) return InvalidRequest();
            var prepared = await service.PrepareAsync(drawId, limit, request.DestinationId!, request.Template ?? "", context.RequestAborted);
            if (prepared is null) return Results.NotFound(DrawNotFound);

            var rendering = prepared.Rendering;
            // Text holding a private identity or a credential is never shown back; only the error codes are.
            var text = rendering.HasSensitiveContent ? null : rendering.Text;
            return Results.Ok(new ChatAnnouncementPreviewResponse(
                drawId, limit.Platform, prepared.DestinationId, prepared.Record.WinnerDisplayName, prepared.Record.PrizeName,
                text, text is null ? 0 : ChatAnnouncementTemplate.TextLength(text), limit.MaxLength, rendering.TemplateVersion, prepared.IdempotencyKey,
                rendering.Errors.Count == 0 ? prepared.PreviewDigest : null, rendering.Errors, prepared.BlockReason, prepared.ExistingAttempt));
        }).RequireRateLimiting("sensitive");

        app.MapPost("/api/lottery-draw-records/{drawId:guid}/announcements", async (
            Guid drawId,
            ChatAnnouncementRequest request,
            HttpContext context,
            ChatAnnouncementService service,
            ObsSessionAccess sessionAccess) =>
        {
            var denied = ObsSessionAccess.DeniedResult(sessionAccess.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            if (Validate(request) is not { } limit) return InvalidRequest();
            var prepared = await service.PrepareAsync(drawId, limit, request.DestinationId!, request.Template ?? "", context.RequestAborted);
            if (prepared is null) return Results.NotFound(DrawNotFound);
            if (prepared.Rendering.Errors.Count > 0)
                return Results.BadRequest(new { error = "公告內容未通過檢查，請修正後重新預覽。", errors = prepared.Rendering.Errors });
            // A settled or in-flight attempt for this exact announcement is the answer; never send it twice.
            if (prepared.ExistingAttempt is { Status: not ChatAnnouncementStatus.Pending } existing) return Results.Ok(existing);
            if (prepared.BlockReason is not null)
                return Results.Conflict(new { error = "此目的地目前無法送出公告。", blockReason = prepared.BlockReason });
            // The host confirms the text the preview showed; if the draw, template or destination changed since, nothing is sent.
            if (!string.Equals(request.PreviewDigest, prepared.PreviewDigest, StringComparison.Ordinal))
                return Results.Conflict(new { error = "公告內容和預覽不同，請重新預覽確認後再送出。", conflictReason = "preview_stale" });

            var sent = await service.SendAsync(prepared);
            if (sent.ConflictReason is not null)
                return Results.Conflict(new { error = "此公告已有一筆尚未送出的紀錄，但內容與這次預覽不同，因此沒有送出。", conflictReason = sent.ConflictReason });
            return sent.Claimed
                ? Results.Created($"/api/lottery-draw-records/{drawId:D}/announcements/{sent.Attempt.AttemptId:D}", sent.Attempt)
                : Results.Ok(sent.Attempt);
        }).RequireRateLimiting("sensitive");

        app.MapGet("/api/lottery-draw-records/{drawId:guid}/announcements", async (
            Guid drawId,
            HttpContext context,
            CoreLotteryDrawHistoryRepository draws,
            ChatAnnouncementAttemptRepository attempts,
            ObsSessionAccess sessionAccess) =>
        {
            var denied = ObsSessionAccess.DeniedResult(sessionAccess.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            if (await draws.FindAsync(drawId, context.RequestAborted) is null) return Results.NotFound(DrawNotFound);
            return Results.Ok(new ChatAnnouncementAttemptList(await attempts.ListForDrawAsync(drawId, context.RequestAborted)));
        }).RequireRateLimiting("sensitive");

        app.MapPost("/api/lottery-draw-records/{drawId:guid}/announcements/{attemptId:guid}/reconcile", async (
            Guid drawId,
            Guid attemptId,
            HttpContext context,
            ChatAnnouncementService service,
            ChatAnnouncementAttemptRepository attempts,
            ObsSessionAccess sessionAccess) =>
        {
            var denied = ObsSessionAccess.DeniedResult(sessionAccess.RequireAdmin(context.Request));
            if (denied is not null) return denied;
            var attempt = await attempts.FindAsync(attemptId, context.RequestAborted);
            if (attempt is null || attempt.DrawId != drawId) return Results.NotFound(new { error = "尚未找到此公告送出紀錄。" });
            if (!ChatAnnouncementStatus.CanReconcile(attempt.Status))
                return Results.Conflict(new { error = "只有送出中或結果未知的公告可以對帳。" });

            if (service.IsStillSending(attempt))
                return Results.Conflict(new { error = "公告仍在送出中，請等送出逾時後再對帳。" });

            var reconciled = await service.ReconcileAsync(attempt);
            return reconciled is null
                ? Results.Conflict(new { error = "此平台目前沒有可對帳的 adapter。" })
                : Results.Ok(reconciled);
        }).RequireRateLimiting("sensitive");
    }

    private static ChatAnnouncementPlatformLimit? Validate(ChatAnnouncementRequest request)
    {
        if (request.DestinationId is not { Length: <= MaxDestinationIdLength } destinationId
            || destinationId.Any(char.IsControl)
            || request.Template is { Length: > MaxTemplateLength })
            return null;
        return ChatAnnouncementTemplate.FindPlatform(request.Platform);
    }

    private static IResult InvalidRequest() =>
        Results.BadRequest(new { error = "公告平台、目的地或模板格式無效。", errors = Array.Empty<ChatAnnouncementTemplateError>() });
}

/// <param name="PreviewDigest">From the preview the host confirmed; required to send, ignored by preview.</param>
internal sealed record ChatAnnouncementRequest(string? Platform, string? DestinationId, string? Template, string? PreviewDigest = null);

internal sealed record ChatAnnouncementDestinationsResponse(
    IReadOnlyList<ChatAnnouncementDestination> Destinations,
    IReadOnlyList<string> Variables,
    string DefaultTemplate);

internal sealed record ChatAnnouncementPreviewResponse(
    Guid DrawId,
    string Platform,
    string DestinationId,
    string WinnerDisplayName,
    string PrizeName,
    string? Text,
    int Length,
    int MaxLength,
    string TemplateVersion,
    string IdempotencyKey,
    string? PreviewDigest,
    IReadOnlyList<ChatAnnouncementTemplateError> Errors,
    string? BlockReason,
    ChatAnnouncementAttempt? ExistingAttempt);

internal sealed record ChatAnnouncementAttemptList(IReadOnlyList<ChatAnnouncementAttempt> Items);
