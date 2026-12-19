using System.Text;
using EasyLotteryApplication.DonateActivities;
using EasyLotteryApplication.Payments;
using EasyLotteryInfrastructure;
using MediatR;
using EasyLotteryApi.Activities.Donate;
using EasyLotteryApi.Activities.Donate.Endpoints;
using EasyLotteryApi.Activities.PokeBox.Endpoints;
using EasyLotteryApi.Activities.ActivityResults.Endpoints;
using EasyLotteryApi.Activities.LotteryDraws.ChatAnnouncements;
using EasyLotteryApi.Activities.LotteryDraws.Endpoints;
using EasyLotteryApi.Activities.Roulette.Endpoints;
using EasyLotteryApi.Passkey;
using EasyLotteryApi.Passkey.Endpoints;
using EasyLotteryApi.Obs;
using EasyLotteryApi.Obs.Endpoints;
using EasyLotteryApi.Payments;
using EasyLotteryApi.Payments.Endpoints;
using EasyLotteryApi.Security;
using EasyLotteryApi.Security.Endpoints;
using EasyLotteryApi.Settings;
using EasyLotteryApi.Settings.Endpoints;
using EasyLotteryApi.Storage;
using EasyLotteryApi.Storage.Endpoints;
using EasyLotteryApi.Tunnel;
using EasyLotteryApi.Tunnel.Endpoints;
using EasyLotteryApi.Shop;
using EasyLotteryApi.Interactions;
using EasyLotteryApi.Lottery;
using EasyLotteryApplication.Interactions;
using EasyLotteryDomain.Services;
using EasyLotteryDomain.Models.Obs;
using EasyLotteryInfrastructure.Settings;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpsPolicy;
using Microsoft.AspNetCore.HttpOverrides;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
var storageDirectory = builder.Configuration["Storage:Directory"]
    ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(storageDirectory);
builder.Services.AddDataProtection()
    .SetApplicationName("EasyLottery")
    .PersistKeysToFileSystem(new DirectoryInfo(storageDirectory));
builder.Services.Configure<HttpsRedirectionOptions>(options => options.RedirectStatusCode = StatusCodes.Status308PermanentRedirect);
builder.Services.AddSignalR();
builder.Services.AddSingleton<TunnelRuntimeService>();
builder.Services.AddSingleton<IPaymentProvider, EcpayBroadcasterPaymentProvider>();
builder.Services.AddSingleton<IPaymentProvider, NewebPayDonationPaymentProvider>();
builder.Services.AddSingleton<PaymentProviderFactory>();
builder.Services.AddEasyLotteryInfrastructure();
builder.Services.AddScoped<SystemSettingsService>();
builder.Services.AddScoped<YouTubeServiceHelper>();
builder.Services.AddScoped<ILotteryYouTubeClient, LotteryYouTubeClient>();
builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblies(typeof(GetDonateActivitiesQuery).Assembly, typeof(DependencyInjection).Assembly));
var adminTokenOptions = AdminTokenSecurityOptions.Load(builder.Configuration);
var adminPasskeyOptions = AdminPasskeyOptions.Load(builder.Configuration);
builder.Services.AddSingleton(adminTokenOptions);
builder.Services.AddSingleton(adminPasskeyOptions);
builder.Services.AddSingleton<AdminTokenIssuancePolicy>();
builder.Services.AddSingleton<ObsSessionTokenService>();
builder.Services.AddSingleton<ObsSessionAccess>();
builder.Services.AddSingleton<PasskeyStateStore>();
builder.Services.AddSingleton<PasskeyAuthenticationService>();
builder.Services.AddSingleton<ObsSettingsProjectionService>();
var sensitivePermitLimit = builder.Environment.IsDevelopment()
    && builder.Configuration.GetValue<bool>("Testing:EnableAdminSessionToken")
    ? Math.Max(60, builder.Configuration.GetValue<int?>("Testing:SensitivePermitLimit") ?? 60)
    : 60;
var authenticationPermitLimit = builder.Environment.IsDevelopment()
    && builder.Configuration.GetValue<bool>("Testing:EnableAdminSessionToken")
    ? Math.Max(5, builder.Configuration.GetValue<int?>("Testing:AuthenticationPermitLimit") ?? 5)
    : 5;
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("authentication", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = authenticationPermitLimit, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.AddPolicy("sensitive", context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = sensitivePermitLimit, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6, QueueLimit = 0 }));
});
builder.Services.AddSingleton<PaymentCallbackProcessor>();
builder.Services.AddSingleton<PokeService>();
builder.Services.AddSingleton<RouletteService>();
builder.Services.AddSingleton<LiveDrawSessionService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<IdentityLinkService>();
builder.Services.AddSingleton<PlatformConnectionService>();
builder.Services.AddSingleton<InteractionRoundService>();
builder.Services.AddSingleton<EligibilitySnapshotService>();
builder.Services.AddSingleton<InteractionStateBroadcaster>();
builder.Services.AddSingleton<IPlatformConnector, YouTubeChatConnector>();
builder.Services.AddSingleton<IPlatformConnector, TwitchChatConnector>();
builder.Services.AddSingleton<IPlatformConnector, DiscordChatConnector>();
// No real chat platform can send yet; the in-process mock exists only for Development test runs.
if (builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Testing:EnableMockChatAnnouncementAdapter"))
    builder.Services.AddSingleton<IChatAnnouncementAdapter, MockChatAnnouncementAdapter>();
builder.Services.AddSingleton<ChatAnnouncementService>();
builder.Services.AddHttpClient();
builder.Services.AddHttpClient<CardHubClient>(client => client.Timeout = TimeSpan.FromSeconds(10))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<HubLinkSettingsService>();
builder.Services.AddHealthChecks()
    .AddCheck<StorageHealthCheck>("storage", tags: ["ready"]);
builder.Services.AddScoped<AiCongratulationProvider>();

var forwardedHeadersOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedHeadersOptions.KnownIPNetworks.Clear();
forwardedHeadersOptions.KnownProxies.Clear();
foreach (var trustedProxy in adminTokenOptions.TrustedProxyIps)
{
    forwardedHeadersOptions.KnownProxies.Add(trustedProxy);
}

var app = builder.Build();

if (adminTokenOptions.TrustedProxyIps.Count > 0)
{
    app.UseForwardedHeaders(forwardedHeadersOptions);
}

app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["X-Frame-Options"] = "DENY";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        context.Response.Headers["Content-Security-Policy"] = "default-src 'self'; connect-src 'self' ws: wss:; img-src 'self' data: https:; style-src 'self' 'unsafe-inline'; script-src 'self'; frame-ancestors 'none'";
        return Task.CompletedTask;
    });
    await next();
});

if (app.Configuration.GetValue("Security:ForceHttps", !app.Environment.IsDevelopment()))
{
    app.UseHttpsRedirection();
}

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var (statusCode, title, detail) = exception switch
    {
        ConfigurationConcurrencyException concurrency =>
            (StatusCodes.Status409Conflict, "設定版本衝突", concurrency.Message),
        YamlStorageException =>
            (StatusCodes.Status503ServiceUnavailable, "設定儲存資料無法使用", "設定檔格式損壞或正在復原，請檢查儲存診斷與備份。"),
        _ =>
            (StatusCodes.Status500InternalServerError, "伺服器發生未預期錯誤", "請稍後再試，並檢查伺服器記錄。")
    };

    context.Response.StatusCode = statusCode;
    await Results.Problem(statusCode: statusCode, title: title, detail: detail).ExecuteAsync(context);
}));

app.UseStaticFiles();
app.Use(async (context, next) =>
{
    // Normal API payloads stay small; media assets have their own repository limit
    // and need enough room for multipart boundaries.
    var configuredAssetBytes = ObsAssetLimits.ReadMaxAssetBytes(app.Configuration["Storage:MaxAssetBytes"]);
    var maxRequestBytes = context.Request.Method == HttpMethods.Post
        && context.Request.Path.Value?.Equals("/api/lottery-draw-records", StringComparison.OrdinalIgnoreCase) == true
        ? 16L * 1024 * 1024
        : context.Request.Path.StartsWithSegments("/api/obs-assets/import")
        ? ObsAssetLimits.MaximumPackageBytes + ObsAssetLimits.RequestOverheadBytes
        : context.Request.Path.StartsWithSegments("/api/obs-assets")
        ? configuredAssetBytes + ObsAssetLimits.RequestOverheadBytes
        : 1_048_576L;
    var bodySizeFeature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
    if (bodySizeFeature is { IsReadOnly: false }) bodySizeFeature.MaxRequestBodySize = maxRequestBytes;
    if (context.Request.ContentLength > maxRequestBytes)
    {
        app.Logger.LogWarning("Security request rejected: payload too large for {Method} {Path} from {RemoteIp}", context.Request.Method, context.Request.Path, context.Connection.RemoteIpAddress);
        context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
        return;
    }
    await next();
    if (context.Response.StatusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status429TooManyRequests)
    {
        app.Logger.LogWarning("Security request rejected: HTTP {StatusCode} for {Method} {Path} from {RemoteIp}", context.Response.StatusCode, context.Request.Method, context.Request.Path, context.Connection.RemoteIpAddress);
    }
});
app.UseRateLimiter();

app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
});
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});

app.MapSettingsEndpoints();
app.MapSettingsResourceEndpoints();
app.MapShopEndpoints();
app.MapPasskeyEndpoints();
app.MapObsSessionEndpoints();
app.MapAiCongratulationEndpoints();
app.MapOvertimeFeedEndpoints();
app.MapPaymentEndpoints();
app.MapDonateActivityEndpoints();
app.MapPokeTemplateEndpoints();
app.MapRouletteTemplateEndpoints();
app.MapActivityResultEndpoints();
app.MapCoreLotteryDrawEndpoints();
app.MapChatAnnouncementEndpoints();
app.MapLotteryYouTubeEndpoints();
app.MapObsAssetEndpoints();
app.MapStorageEndpoints();
app.MapResultNotificationEndpoints();
app.MapTunnelEndpoints();
app.MapLiveDrawSessionEndpoints();
app.MapPlatformConnectionEndpoints();
app.MapIdentityLinkEndpoints();
app.MapInteractionRoundEndpoints();
app.MapHub<OvertimeHub>("/hubs/overtime");
app.MapHub<LiveDrawHub>("/hubs/live-draw");
app.MapHub<InteractionHub>("/hubs/interactions");

// API namespaces never fall through to an HTML application shell. Specific
// endpoints (including SignalR negotiate/connect) take precedence over these.
app.Map("/api/{**path}", () => Results.Problem(statusCode: 404, title: "找不到 API 端點"));
app.Map("/hubs/{**path}", () => Results.Problem(statusCode: 404, title: "找不到 Hub 端點"));

// Register each Vue page with its compatibility redirect.
void MapVuePage(string pattern)
{
    app.MapFallbackToFile(pattern, "vue/index.html");
    var legacyPattern = "/legacy" + pattern.Replace(":guid", "");
    app.MapMethods(legacyPattern, [HttpMethods.Get, HttpMethods.Head], (HttpContext context) =>
        Results.Redirect(context.Request.Path.Value!["/legacy".Length..] + context.Request.QueryString));
}

MapVuePage("/about");
app.MapFallbackToFile("/", "vue/index.html");
app.MapMethods("/legacy", [HttpMethods.Get, HttpMethods.Head], (HttpContext context) => Results.Redirect("/" + context.Request.QueryString));
app.MapMethods("/legacy/system/card-hub", [HttpMethods.Get, HttpMethods.Head], (HttpContext context) => Results.Redirect("/system/card-hub" + context.Request.QueryString));
app.MapMethods("/legacy/shop/{**path}", [HttpMethods.Get, HttpMethods.Head], (HttpContext context) =>
    Results.Redirect(context.Request.Path.Value!["/legacy".Length..] + context.Request.QueryString));
app.MapMethods("/legacy/{**path}", [HttpMethods.Get, HttpMethods.Head], () => Results.NotFound());
app.MapMethods("/pokebox/editor/{id:int}", [HttpMethods.Get, HttpMethods.Head], (int id) => Results.Redirect($"/pokebox?edit={id}"));
app.MapMethods("/roulette/editor/{id:int}", [HttpMethods.Get, HttpMethods.Head], (int id) => Results.Redirect($"/roulette?edit={id}"));
MapVuePage("/privacy-policy");
MapVuePage("/login");
MapVuePage("/system/access");
MapVuePage("/system/payment");
MapVuePage("/system/youtube-login");
MapVuePage("/system/audit");
MapVuePage("/system/backups");
MapVuePage("/system/obs-layouts");
MapVuePage("/system/obs-assets");
MapVuePage("/system/sound-cues");
MapVuePage("/system/visual-styles");
if (app.Configuration.GetValue<bool>("Shop:Enabled"))
{
    app.MapFallbackToFile("/system/card-hub", "vue/index.html");
    app.MapFallbackToFile("/shop", "vue/index.html");
    app.MapFallbackToFile("/shop/{**path:nonfile}", "vue/index.html");
}
MapVuePage("/activity-results");
MapVuePage("/lottery-draw-records");
MapVuePage("/donate-lottery-records");
MapVuePage("/donate-activities");
MapVuePage("/roulette");
MapVuePage("/roulette/preview/{id}");
MapVuePage("/obs/roulette/{publicId:guid}");
MapVuePage("/obs/pokebox/{publicId:guid}");
MapVuePage("/obs/overtime");
MapVuePage("/obs/donate/{activityRouteKey}");
MapVuePage("/obs/interaction-vote/{roundId:guid}");
MapVuePage("/obs/interaction-notice/{roundId:guid}");
MapVuePage("/obs/interaction-status/{roundId:guid}");
MapVuePage("/obs/interaction-leaderboard/{roundId:guid}");
MapVuePage("/pokebox");
MapVuePage("/pokebox/preview/{id}");
MapVuePage("/interactions/rounds");
MapVuePage("/interactions/identity-link");
MapVuePage("/market");
MapVuePage("/system/platform-connections");
MapVuePage("/activity/overtime");

app.MapGet("/api/test/session-token", (IHostEnvironment environment, IConfiguration configuration, ObsSessionTokenService tokens) =>
{
    if (!environment.IsDevelopment() || !configuration.GetValue<bool>("Testing:EnableAdminSessionToken"))
    {
        return Results.NotFound();
    }

    // Test-only bridge for browser E2E setup; never issues tokens in production.
    var issued = tokens.IssueAdminToken();
    return Results.Ok(new SessionTokenResponse(issued.Token, issued.ExpiresAtUtc));
});

app.MapFallback("{*path:nonfile}", async context =>
{
    context.Response.StatusCode = StatusCodes.Status404NotFound;
    if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
    {
        await Results.Problem(statusCode: 404, title: "找不到端點").ExecuteAsync(context);
        return;
    }

    var shell = app.Environment.WebRootFileProvider.GetFileInfo("vue/index.html");
    if (!shell.Exists) return;

    context.Response.ContentType = "text/html; charset=utf-8";
    context.Response.Headers.CacheControl = "no-cache";
    context.Response.ContentLength = shell.Length;
    if (!HttpMethods.IsHead(context.Request.Method))
    {
        await using var stream = shell.CreateReadStream();
        await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
    }
});

await app.RunAsync();

public partial class Program;
