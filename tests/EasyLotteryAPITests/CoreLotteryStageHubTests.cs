using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Channels;
using EasyLotteryApi.Obs;
using EasyLotteryApi.Security;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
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
            Assert.AreEqual(System.Net.HttpStatusCode.NoContent, (await owner.DeleteAsync("/api/session")).StatusCode);
            await revoked.Closed.Task.WaitAsync(TimeSpan.FromSeconds(25));
            Assert.AreEqual(HubConnectionState.Disconnected, revoked.Connection.State);
        }
        finally
        {
            DeleteDirectory(directory);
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
