using EasyLotteryApi.Obs;
using EasyLotteryApi.Security;

namespace EasyLotteryApi.Security.Endpoints;

internal static class ObsSessionEndpoints
{
    public static void MapObsSessionEndpoints(this WebApplication app)
    {
        // Keep the old route explicit so the SPA fallback cannot turn an auth API typo into HTML.
        app.MapGet("/api/session-token", () => Results.NotFound());

        app.MapPost("/api/obs-sessions", (ObsTokenRequest request, HttpContext context, ObsSessionAccess access, ObsSessionTokenService tokens) =>
        {
            var denied = ObsSessionAccess.DeniedResult(access.RequireAdmin(context.Request));
            if (denied is not null) return denied;

            if (!ObsResourceKinds.TryParse(request.ResourceKind, out var kind))
                return Results.BadRequest(new { error = "不支援的 OBS 資源類型。" });
            if (string.IsNullOrWhiteSpace(request.ResourceId))
                return Results.BadRequest(new { error = "OBS resourceId 不可為空。" });

            var scopes = new HashSet<ObsSessionScope>();
            foreach (var value in request.Scopes)
            {
                if (!ObsSessionScopes.TryParse(value, out var scope))
                    return Results.BadRequest(new { error = "OBS scope 只能使用 read 或 control。" });
                scopes.Add(scope);
            }

            if (scopes.Count == 0)
                return Results.BadRequest(new { error = "OBS scope 只能使用 read 或 control。" });
            if (ObsResourceKinds.ReadOnly.Contains(kind) && scopes.Contains(ObsSessionScope.Control))
                return Results.BadRequest(new { error = "此 OBS 資源只能簽發唯讀 scope。" });

            var issued = tokens.IssueObsToken(kind, request.ResourceId, scopes);
            return Results.Ok(new SessionTokenResponse(issued.Token, issued.ExpiresAtUtc));
        }).RequireRateLimiting("sensitive");

        app.MapDelete("/api/session", async (HttpContext context, ObsSessionAccess access, ObsSessionTokenService tokens, CoreLotteryStageSubscriptions stageSubscriptions) =>
        {
            var token = context.Request.Headers[ObsSessionTokenService.HeaderName].ToString();
            if (string.IsNullOrWhiteSpace(token)) return Results.Unauthorized();
            if (tokens.Revoke(token) is { } tokenId) await stageSubscriptions.RevokeAsync(tokenId);
            return Results.NoContent();
        });

    }
}

public sealed record ObsTokenRequest(string ResourceKind, string ResourceId, string[] Scopes);
public sealed record SessionTokenResponse(string Token, DateTimeOffset ExpiresAtUtc);
