using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using EasyLotteryApi.Obs;
using EasyLotteryApi.Security;
using EasyLotteryApplication.Settings;
using EasyLotteryInfrastructure.Settings;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using static EasyLotteryApiTests.CoreLotteryStageApiTests;

namespace EasyLotteryApiTests;

[TestClass]
public sealed class CoreLotteryStageHubTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [TestMethod]
    public async Task JoinStage_SendsCurrentSnapshotThenOrderedChangesAndRestoresOnReconnect()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
            var token = ReadToken(factory, stageId);

            await using var first = await JoinAsync(factory, stageId, token);
            var initial = await first.NextAsync();
            Assert.AreEqual(stageId, initial!.Value.GetProperty("stageId").GetGuid());
            var lastRevision = initial.Value.GetProperty("revision").GetInt64();

            await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 3, entryCount = 4, currentPrize = "即時獎" });
            await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 5 });
            var drawId = Guid.Parse("c0d1e2f3-0415-4a6b-8c7d-9e0f1a2b3c4d");
            await admin.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(drawId, "即時得獎者", "即時獎"));
            await admin.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(drawId, "即時得獎者", "即時獎"));

            for (var expected = 0; expected < 3; expected++)
            {
                var snapshot = (await first.NextAsync())!.Value;
                var revision = snapshot.GetProperty("revision").GetInt64();
                Assert.IsTrue(revision > lastRevision, $"revision {revision} after {lastRevision}");
                lastRevision = revision;
            }
            Assert.IsFalse(await first.HasMoreAsync(TimeSpan.FromMilliseconds(500)), "an idempotent retry must not broadcast again");

            await using var reconnected = await JoinAsync(factory, stageId, token);
            var restored = (await reconnected.NextAsync())!.Value;
            Assert.AreEqual(lastRevision, restored.GetProperty("revision").GetInt64());
            Assert.AreEqual(JsonValueKind.Null, restored.GetProperty("countdownEndsAtUtc").ValueKind);
            Assert.AreEqual(drawId, restored.GetProperty("reveals").EnumerateArray().Single().GetProperty("drawId").GetGuid());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task JoinStage_RejectsWrongStageKindAndScope()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
            var tokens = factory.Services.GetRequiredService<ObsSessionTokenService>();

            foreach (var token in new[]
            {
                "not-a-token",
                tokens.IssueObsToken(ObsResourceKind.CoreLottery, Guid.NewGuid().ToString(), [ObsSessionScope.Read]).Token,
                tokens.IssueObsToken(ObsResourceKind.InteractionRound, stageId.ToString(), [ObsSessionScope.Read]).Token,
                tokens.IssueObsToken(ObsResourceKind.CoreLottery, stageId.ToString(), [ObsSessionScope.Control]).Token
            })
            {
                await using var connection = Connect(factory);
                var received = Channel.CreateUnbounded<JsonElement?>();
                connection.On<JsonElement?>(CoreLotteryStageHub.StateChangedEvent, snapshot => received.Writer.TryWrite(snapshot));
                await connection.StartAsync();
                var error = await Assert.ThrowsExactlyAsync<HubException>(() => connection.InvokeAsync("JoinStage", stageId, token));
                StringAssert.Contains(error.Message, CoreLotteryStageHub.InvalidTokenMessage);
                await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 3 });
                await Task.Delay(300);
                Assert.IsFalse(received.Reader.TryRead(out _), "a rejected join must not receive stage data");
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task JoinStage_RotationPushesNullAndExpiryClosesTheConnection()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();

            await using var rotated = await JoinAsync(factory, stageId, ReadToken(factory, stageId));
            await rotated.NextAsync();
            await admin.PostAsync("/api/core-lottery/stage/rotate", null);
            Assert.IsNull(await rotated.NextAsync(), "overlays on the rotated-away stage receive an empty state");

            var newStageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
            var shortLived = factory.Services.GetRequiredService<ObsSessionTokenService>()
                .IssueObsToken(ObsResourceKind.CoreLottery, newStageId.ToString(), [ObsSessionScope.Read], TimeSpan.FromSeconds(2)).Token;
            await using var expiring = await JoinAsync(factory, newStageId, shortLived);
            await expiring.NextAsync();
            await expiring.Closed.Task.WaitAsync(Wait);
            Assert.AreEqual(HubConnectionState.Disconnected, expiring.Connection.State);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task JoinStage_RevocationClosesTheConnectionAndRejoinReplacesTheTokenWatch()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
            var tokens = factory.Services.GetRequiredService<ObsSessionTokenService>();

            var shortLived = tokens.IssueObsToken(ObsResourceKind.CoreLottery, stageId.ToString(), [ObsSessionScope.Read], TimeSpan.FromSeconds(2)).Token;
            await using var rejoined = await JoinAsync(factory, stageId, shortLived);
            await rejoined.NextAsync();
            await rejoined.Connection.InvokeAsync("JoinStage", stageId, ReadToken(factory, stageId));
            await rejoined.NextAsync();
            await Task.Delay(TimeSpan.FromSeconds(4));
            Assert.AreEqual(HubConnectionState.Connected, rejoined.Connection.State, "the replaced short-lived token must not close the connection");

            var revocable = ReadToken(factory, stageId);
            await using var revoked = await JoinAsync(factory, stageId, revocable);
            await revoked.NextAsync();
            using var owner = TokenClient(factory, revocable);
            Assert.AreEqual(HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/session")).StatusCode);
            await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 5 });
            Assert.IsNotNull(await rejoined.NextAsync(), "the update is broadcast to connections that still hold a valid token");
            Assert.IsFalse(await revoked.HasMoreAsync(TimeSpan.FromMilliseconds(500)), "a revoked token must not receive the next update");
            await revoked.Closed.Task.WaitAsync(Wait);
            Assert.AreEqual(HubConnectionState.Disconnected, revoked.Connection.State);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task JoinStage_RotationReachesOldOverlaysEvenWhenTheAdminRequestIsCancelled()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactoryWithHeldRemoval(directory, out var removal);
            using var admin = AdminClient(factory);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
            var oldToken = ReadToken(factory, stageId);
            await using var old = await JoinAsync(factory, stageId, oldToken);
            await old.NextAsync();

            using var cancel = new CancellationTokenSource();
            var rotate = admin.PostAsync("/api/core-lottery/stage/rotate", null, cancel.Token);
            if (await Task.WhenAny(removal.Reached.Task, rotate).WaitAsync(Wait) == rotate)
                Assert.Fail($"rotate ended before telling old overlays: {(rotate.IsCompletedSuccessfully ? rotate.Result.StatusCode : rotate.Exception?.GetBaseException().Message)}");
            // The admin request is gone before the send to old overlays goes out.
            cancel.Cancel();
            removal.Release.SetResult();

            Assert.IsNull(await old.NextAsync(), "the old overlay is told its stage is gone");
            await Assert.ThrowsAsync<OperationCanceledException>(() => rotate);
            using var oldObs = TokenClient(factory, oldToken);
            Assert.AreEqual(HttpStatusCode.NotFound, (await oldObs.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Rotate_ReturnsTheNewStageWhenTellingOldOverlaysFails()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactoryWithHeldRemoval(directory, out var removal);
            removal.Fail = true;
            using var admin = AdminClient(factory);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();

            var rotated = (await ReadJsonAsync(await admin.PostAsync("/api/core-lottery/stage/rotate", null))).GetProperty("stageId").GetGuid();

            Assert.AreNotEqual(stageId, rotated);
            Assert.AreEqual(rotated, (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task SqliteBackupRestore_KeepsTheRotatedStageAndTellsItsOverlays()
    {
        var directory = CreateTestDirectory();
        try
        {
            Guid oldStageId, stageId;
            long revision;
            await using (var factory = CreateFactory(directory, "sqlite"))
            {
                using var admin = AdminClient(factory);
                oldStageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
                var backupId = await CreateSettingsBackupAsync(factory, admin);

                stageId = (await ReadJsonAsync(await admin.PostAsync("/api/core-lottery/stage/rotate", null))).GetProperty("stageId").GetGuid();
                await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 6, entryCount = 9, currentPrize = "還原後獎" });
                Assert.AreEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(Guid.NewGuid(), "備份後得獎者", "還原後獎"))).StatusCode);
                await using var overlay = await JoinAsync(factory, stageId, ReadToken(factory, stageId));
                var beforeRestore = (await overlay.NextAsync())!.Value;
                Assert.AreEqual(1, beforeRestore.GetProperty("reveals").GetArrayLength());

                Assert.AreEqual(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/settings/backups/{backupId}/restore", null)).StatusCode);

                var told = (await overlay.NextAsync())!.Value;
                Assert.AreEqual(stageId, told.GetProperty("stageId").GetGuid());
                revision = told.GetProperty("revision").GetInt64();
                Assert.IsTrue(revision > beforeRestore.GetProperty("revision").GetInt64(), $"revision {revision} after restore");
                Assert.AreEqual(6, told.GetProperty("participantCount").GetInt32());
                Assert.AreEqual(0, told.GetProperty("reveals").GetArrayLength(), "reveals come from the restored draw records");
                await AssertStageAsync(factory, admin, stageId, revision, oldStageId);
            }

            await using (var restarted = CreateFactory(directory, "sqlite"))
            {
                using var admin = AdminClient(restarted);
                await AssertStageAsync(restarted, admin, stageId, revision, oldStageId);
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task SqliteBackupRestore_FromBeforeTheStageExistedKeepsTheStage()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory, "sqlite");
            using var admin = AdminClient(factory);
            var backupId = await CreateSettingsBackupAsync(factory, admin);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
            await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 2, entryCount = 2, currentPrize = "無舞台備份" });
            await using var overlay = await JoinAsync(factory, stageId, ReadToken(factory, stageId));
            var beforeRestore = (await overlay.NextAsync())!.Value.GetProperty("revision").GetInt64();

            Assert.AreEqual(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/settings/backups/{backupId}/restore", null)).StatusCode);

            var told = (await overlay.NextAsync())!.Value;
            Assert.AreEqual(stageId, told.GetProperty("stageId").GetGuid());
            Assert.IsTrue(told.GetProperty("revision").GetInt64() > beforeRestore);
            await AssertStageAsync(factory, admin, stageId, told.GetProperty("revision").GetInt64());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static async Task<string> CreateSettingsBackupAsync(WebApplicationFactory<Program> factory, HttpClient admin)
    {
        await factory.Services.GetRequiredService<IEasyLotteryConfigRepository>().UpdateAsync(_ => true, CancellationToken.None);
        using var backups = await admin.GetAsync("/api/settings/backups");
        return (await ReadJsonAsync(backups)).EnumerateArray().First().GetProperty("id").GetString()!;
    }

    private static async Task AssertStageAsync(
        WebApplicationFactory<Program> factory, HttpClient admin, Guid stageId, long revision, Guid? rotatedAwayStageId = null)
    {
        var current = await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"));
        Assert.AreEqual(stageId, current.GetProperty("stageId").GetGuid());
        Assert.AreEqual(revision, current.GetProperty("revision").GetInt64());
        using var obs = TokenClient(factory, ReadToken(factory, stageId));
        Assert.AreEqual(HttpStatusCode.OK, (await obs.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);
        if (rotatedAwayStageId is not { } oldStageId) return;
        using var oldObs = TokenClient(factory, ReadToken(factory, oldStageId));
        Assert.AreEqual(HttpStatusCode.NotFound, (await oldObs.GetAsync($"/api/core-lottery/stage/{oldStageId}")).StatusCode);
    }

    private static WebApplicationFactory<Program> CreateFactoryWithHeldRemoval(string directory, out HeldRemovalLifetimeManager removal)
    {
        var factory = CreateFactory(directory).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<HubLifetimeManager<CoreLotteryStageHub>, HeldRemovalLifetimeManager>()));
        removal = (HeldRemovalLifetimeManager)factory.Services.GetRequiredService<HubLifetimeManager<CoreLotteryStageHub>>();
        return factory;
    }

    /// <summary>Holds, or fails, the group send that tells overlays their stage was rotated away.</summary>
    private sealed class HeldRemovalLifetimeManager(ILogger<DefaultHubLifetimeManager<CoreLotteryStageHub>> logger)
        : DefaultHubLifetimeManager<CoreLotteryStageHub>(logger)
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Fail { get; set; }

        public override async Task SendGroupAsync(string groupName, string methodName, object?[] args, CancellationToken cancellationToken = default)
        {
            if (args is [null])
            {
                if (Fail) throw new InvalidOperationException("synthetic hub failure");
                Reached.TrySetResult();
                await Release.Task;
            }
            await base.SendGroupAsync(groupName, methodName, args, cancellationToken);
        }
    }

    private static string ReadToken(WebApplicationFactory<Program> factory, Guid stageId) =>
        factory.Services.GetRequiredService<ObsSessionTokenService>()
            .IssueObsToken(ObsResourceKind.CoreLottery, stageId.ToString(), [ObsSessionScope.Read]).Token;

    private static HubConnection Connect(WebApplicationFactory<Program> factory) =>
        new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/core-lottery"), options =>
            {
                options.Transports = HttpTransportType.LongPolling;
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .Build();

    private static async Task<StageListener> JoinAsync(WebApplicationFactory<Program> factory, Guid stageId, string token)
    {
        var listener = new StageListener(Connect(factory));
        await listener.Connection.StartAsync();
        await listener.Connection.InvokeAsync("JoinStage", stageId, token);
        return listener;
    }

    private sealed class StageListener : IAsyncDisposable
    {
        private readonly Channel<JsonElement?> _snapshots = Channel.CreateUnbounded<JsonElement?>();

        public StageListener(HubConnection connection)
        {
            Connection = connection;
            connection.On<JsonElement?>(CoreLotteryStageHub.StateChangedEvent, snapshot => _snapshots.Writer.TryWrite(snapshot));
            connection.Closed += _ =>
            {
                Closed.TrySetResult();
                return Task.CompletedTask;
            };
        }

        public HubConnection Connection { get; }
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<JsonElement?> NextAsync() => await _snapshots.Reader.ReadAsync().AsTask().WaitAsync(Wait);

        public async Task<bool> HasMoreAsync(TimeSpan within)
        {
            try
            {
                await _snapshots.Reader.WaitToReadAsync().AsTask().WaitAsync(within);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        public ValueTask DisposeAsync() => Connection.DisposeAsync();
    }
}
