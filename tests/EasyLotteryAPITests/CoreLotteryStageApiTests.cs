using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EasyLotteryApi.Security;
using EasyLotteryDomain.Models.Config;
using EasyLotteryInfrastructure.Settings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace EasyLotteryApiTests;

[TestClass]
public sealed class CoreLotteryStageApiTests
{
    private static readonly string[] SnapshotFields =
        ["stageId", "revision", "participantCount", "entryCount", "currentPrize", "countdownEndsAtUtc", "serverTimeUtc", "reveals"];
    private static readonly string[] RevealFields = ["drawId", "winnerDisplayName", "prizeName", "revealedAtUtc"];

    [TestMethod]
    public async Task Stage_WritesRequireAdminAndReadOnlyObsTokenCanOnlyReadItsStage()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var anonymous = factory.CreateClient();
            using var admin = AdminClient(factory);
            var stageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();

            foreach (var response in await SendWritesAsync(anonymous, stageId))
                Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode, response.RequestMessage?.RequestUri?.ToString());
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);

            using var control = await admin.PostAsJsonAsync("/api/obs-sessions", new { resourceKind = "core-lottery", resourceId = stageId.ToString(), scopes = new[] { "read", "control" } });
            Assert.AreEqual(HttpStatusCode.BadRequest, control.StatusCode);
            using var issued = await admin.PostAsJsonAsync("/api/obs-sessions", new { resourceKind = "core-lottery", resourceId = stageId.ToString(), scopes = new[] { "read" } });
            Assert.AreEqual(HttpStatusCode.OK, issued.StatusCode);
            var obsToken = (await ReadJsonAsync(issued)).GetProperty("token").GetString()!;

            using var obs = TokenClient(factory, obsToken);
            Assert.AreEqual(HttpStatusCode.OK, (await obs.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);
            Assert.AreEqual(HttpStatusCode.OK, (await anonymous.GetAsync($"/api/core-lottery/stage/{stageId}?sessionToken={Uri.EscapeDataString(obsToken)}")).StatusCode);
            foreach (var response in await SendWritesAsync(obs, stageId))
                Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode, response.RequestMessage?.RequestUri?.ToString());
            Assert.AreEqual(HttpStatusCode.Forbidden, (await obs.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(Guid.NewGuid(), "合成觀眾", "合成獎"))).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await obs.PutAsJsonAsync("/api/settings/drawing-rules", new { })).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await obs.GetAsync("/api/settings/payments")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await obs.PostAsync($"/api/live-draw/pokebox/{stageId}/reset", null)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await obs.GetAsync("/api/lottery-draw-records")).StatusCode);

            var tokens = factory.Services.GetRequiredService<ObsSessionTokenService>();
            using var otherStage = TokenClient(factory, tokens.IssueObsToken(ObsResourceKind.CoreLottery, Guid.NewGuid().ToString(), [ObsSessionScope.Read]).Token);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await otherStage.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);
            using var otherKind = TokenClient(factory, tokens.IssueObsToken(ObsResourceKind.InteractionRound, stageId.ToString(), [ObsSessionScope.Read]).Token);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await otherKind.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);

            var shortLived = tokens.IssueObsToken(ObsResourceKind.CoreLottery, stageId.ToString(), [ObsSessionScope.Read], TimeSpan.FromSeconds(1)).Token;
            await Task.Delay(TimeSpan.FromSeconds(2));
            using var expired = TokenClient(factory, shortLived);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await expired.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);

            Assert.AreEqual(HttpStatusCode.NoContent, (await obs.DeleteAsync("/api/session")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await obs.GetAsync($"/api/core-lottery/stage/{stageId}")).StatusCode);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Stage_RevealsSavedDrawsOnceAndProjectsOnlyDisplayFields()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var earlierDraw = Guid.Parse("0b7a4a52-5f55-4c49-9c55-3c0d29f11a01");
            Assert.AreEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(earlierDraw, "舞台前得獎者", "舊獎"))).StatusCode);

            var created = await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"));
            Assert.AreEqual(0, created.GetProperty("reveals").GetArrayLength(), "draws saved before the stage existed are not revealed");
            var stageId = created.GetProperty("stageId").GetGuid();

            var display = await ReadJsonAsync(await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 2, entryCount = 3, currentPrize = "  合成禮盒  " }));
            Assert.AreEqual("合成禮盒", display.GetProperty("currentPrize").GetString());
            var displayRevision = display.GetProperty("revision").GetInt64();
            var unchanged = await ReadJsonAsync(await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 2, entryCount = 3, currentPrize = "合成禮盒" }));
            Assert.AreEqual(displayRevision, unchanged.GetProperty("revision").GetInt64(), "an unchanged sync must not bump the revision");

            var countdown = await ReadJsonAsync(await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 10 }));
            Assert.AreEqual(JsonValueKind.String, countdown.GetProperty("countdownEndsAtUtc").ValueKind);
            var countdownRevision = countdown.GetProperty("revision").GetInt64();
            Assert.IsTrue(countdownRevision > displayRevision);

            var drawId = Guid.Parse("4d3c26fa-8a8e-4f0e-a3c4-9e2a3f7b2c11");
            var draw = DrawRequest(drawId, "合成觀眾", "合成禮盒");
            Assert.AreEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/lottery-draw-records", draw)).StatusCode);
            using var obs = TokenClient(factory, factory.Services.GetRequiredService<ObsSessionTokenService>()
                .IssueObsToken(ObsResourceKind.CoreLottery, stageId.ToString(), [ObsSessionScope.Read]).Token);
            var revealed = await ReadJsonAsync(await obs.GetAsync($"/api/core-lottery/stage/{stageId}"));
            var revealedRevision = revealed.GetProperty("revision").GetInt64();
            Assert.IsTrue(revealedRevision > countdownRevision);
            Assert.AreEqual(JsonValueKind.Null, revealed.GetProperty("countdownEndsAtUtc").ValueKind, "a reveal ends the countdown");
            var reveal = revealed.GetProperty("reveals").EnumerateArray().Single();
            Assert.AreEqual(drawId, reveal.GetProperty("drawId").GetGuid());
            Assert.AreEqual("合成觀眾", reveal.GetProperty("winnerDisplayName").GetString());
            Assert.AreEqual("合成禮盒", reveal.GetProperty("prizeName").GetString());
            CollectionAssert.AreEquivalent(SnapshotFields, revealed.EnumerateObject().Select(property => property.Name).ToArray());
            CollectionAssert.AreEquivalent(RevealFields, reveal.EnumerateObject().Select(property => property.Name).ToArray());
            var raw = revealed.GetRawText();
            foreach (var secret in new[] { "ticket-winner", "group-winner", "synthetic-account-1", "第二合成觀眾", "secure-random-index-v1", "synthetic-api-key" })
                Assert.IsFalse(raw.Contains(secret, StringComparison.Ordinal), $"OBS snapshot leaked {secret}");

            Assert.AreEqual(HttpStatusCode.OK, (await admin.PostAsJsonAsync("/api/lottery-draw-records", draw)).StatusCode);
            var afterRetry = await ReadJsonAsync(await obs.GetAsync($"/api/core-lottery/stage/{stageId}"));
            Assert.AreEqual(revealedRevision, afterRetry.GetProperty("revision").GetInt64(), "an idempotent retry must not bump the revision");
            Assert.AreEqual(1, afterRetry.GetProperty("reveals").GetArrayLength());

            var newRound = await ReadJsonAsync(await admin.PostAsync("/api/core-lottery/stage/new-round", null));
            Assert.AreEqual(0, newRound.GetProperty("reveals").GetArrayLength());
            Assert.IsTrue(newRound.GetProperty("revision").GetInt64() > revealedRevision);
            Assert.AreEqual(2, newRound.GetProperty("participantCount").GetInt32(), "a new round keeps the display counts");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Stage_RejectsInvalidDisplayAndCountdownValues()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var before = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("revision").GetInt64();

            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 0 })).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 61 })).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = -1, entryCount = 0, currentPrize = "" })).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 0, entryCount = 1_000_001, currentPrize = "" })).StatusCode);
            Assert.AreEqual(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 0, entryCount = 0, currentPrize = new string('獎', 121) })).StatusCode);

            var after = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("revision").GetInt64();
            Assert.AreEqual(before, after);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Stage_RotationMakesTheOldStageUnreadable()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var tokens = factory.Services.GetRequiredService<ObsSessionTokenService>();
            var oldStageId = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("stageId").GetGuid();
            using var oldObs = TokenClient(factory, tokens.IssueObsToken(ObsResourceKind.CoreLottery, oldStageId.ToString(), [ObsSessionScope.Read]).Token);
            Assert.AreEqual(HttpStatusCode.OK, (await oldObs.GetAsync($"/api/core-lottery/stage/{oldStageId}")).StatusCode);

            var rotated = await ReadJsonAsync(await admin.PostAsync("/api/core-lottery/stage/rotate", null));
            var newStageId = rotated.GetProperty("stageId").GetGuid();
            Assert.AreNotEqual(oldStageId, newStageId);

            Assert.AreEqual(HttpStatusCode.NotFound, (await oldObs.GetAsync($"/api/core-lottery/stage/{oldStageId}")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await oldObs.GetAsync($"/api/core-lottery/stage/{newStageId}")).StatusCode);
            using var newObs = TokenClient(factory, tokens.IssueObsToken(ObsResourceKind.CoreLottery, newStageId.ToString(), [ObsSessionScope.Read]).Token);
            Assert.AreEqual(HttpStatusCode.OK, (await newObs.GetAsync($"/api/core-lottery/stage/{newStageId}")).StatusCode);
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    [DataRow("yaml")]
    [DataRow("sqlite")]
    public async Task Stage_SurvivesRestartWithoutRevisionGoingBack(string provider)
    {
        var directory = CreateTestDirectory();
        try
        {
            Guid stageId;
            long revision;
            var drawId = Guid.Parse("9a1f0c33-2b7e-4f6d-8d0e-5c4b3a291807");
            await using (var factory = CreateFactory(directory, provider))
            {
                using var admin = AdminClient(factory);
                await admin.GetAsync("/api/core-lottery/stage");
                await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 5, entryCount = 8, currentPrize = "持久化獎" });
                Assert.AreEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(drawId, "重啟前得獎者", "持久化獎"))).StatusCode);
                var before = await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"));
                stageId = before.GetProperty("stageId").GetGuid();
                revision = before.GetProperty("revision").GetInt64();
            }

            await using (var restarted = CreateFactory(directory, provider))
            {
                using var admin = AdminClient(restarted);
                var after = await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"));
                Assert.AreEqual(stageId, after.GetProperty("stageId").GetGuid());
                Assert.AreEqual(revision, after.GetProperty("revision").GetInt64());
                Assert.AreEqual(5, after.GetProperty("participantCount").GetInt32());
                Assert.AreEqual(8, after.GetProperty("entryCount").GetInt32());
                Assert.AreEqual("持久化獎", after.GetProperty("currentPrize").GetString());
                Assert.AreEqual(drawId, after.GetProperty("reveals").EnumerateArray().Single().GetProperty("drawId").GetGuid());

                var next = await ReadJsonAsync(await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 5 }));
                Assert.IsTrue(next.GetProperty("revision").GetInt64() > revision);
            }
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Stage_SqliteFullDocumentSaveCannotRestoreARotatedStageOrChangeSettingsETags()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory, "sqlite");
            using var admin = AdminClient(factory);
            await admin.GetAsync("/api/core-lottery/stage");
            var store = factory.Services.GetRequiredService<EasyLotteryInfrastructure.Settings.SqliteConfigStore>();
            var stale = await store.LoadAsync();
            using var etagBefore = await admin.GetAsync("/api/settings/visual-style");

            var rotated = await ReadJsonAsync(await admin.PostAsync("/api/core-lottery/stage/rotate", null));
            await admin.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 4, entryCount = 4, currentPrize = "ETag 獎" });
            using var etagAfter = await admin.GetAsync("/api/settings/visual-style");
            Assert.AreEqual(etagBefore.Headers.ETag?.Tag, etagAfter.Headers.ETag?.Tag, "stage writes must not change settings ETags");

            await store.SaveAsync(stale);
            var after = await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"));
            Assert.AreEqual(rotated.GetProperty("stageId").GetGuid(), after.GetProperty("stageId").GetGuid());
            Assert.IsTrue(after.GetProperty("revision").GetInt64() > rotated.GetProperty("revision").GetInt64());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    [DataRow("yaml", "new-round")]
    [DataRow("yaml", "rotate")]
    [DataRow("sqlite", "new-round")]
    [DataRow("sqlite", "rotate")]
    public async Task Stage_RevealOfADrawFromAnEndedRoundLeavesTheNextRoundUntouched(string provider, string roundChange)
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory, provider);
            using var admin = AdminClient(factory);
            await admin.GetAsync("/api/core-lottery/stage");

            // The draw endpoint saves the record, then updates the stage; another admin action lands in between.
            var saved = await factory.Services.GetRequiredService<CoreLotteryDrawHistoryRepository>()
                .SaveAsync(Guid.NewGuid(), "ticket-winner", SingleEntryRules(), [SingleEntrant()]);
            await admin.PostAsync($"/api/core-lottery/stage/{roundChange}", null);
            var countdown = await ReadJsonAsync(await admin.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 30 }));
            var stale = await factory.Services.GetRequiredService<CoreLotteryStageRepository>().RecordRevealAsync(saved.Record.DrawnAtUtc);

            Assert.IsNull(stale, "a reveal from the ended round must not produce a snapshot to broadcast");
            var after = await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"));
            Assert.AreEqual(countdown.GetProperty("revision").GetInt64(), after.GetProperty("revision").GetInt64());
            Assert.AreEqual(countdown.GetProperty("countdownEndsAtUtc").GetString(), after.GetProperty("countdownEndsAtUtc").GetString());
            Assert.AreEqual(0, after.GetProperty("reveals").GetArrayLength());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Stage_WritesNothingWhenAMutationChangesNothing()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            var stagePath = factory.Services.GetRequiredService<YamlCoreLotteryStageDocumentRepository>().StoragePath;
            string[] StageFiles() => Directory.GetFiles(directory, Path.GetFileName(stagePath) + "*").Order().ToArray();
            var beforeDraw = File.ReadAllText(stagePath);
            var filesBeforeDraw = StageFiles();
            var resultsBackupsBefore = Directory.GetFiles(directory, "activity-results.yaml.bak.*").Length;

            Assert.AreEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(Guid.NewGuid(), "無舞台得獎者", "無舞台獎"))).StatusCode);
            CollectionAssert.AreEqual(filesBeforeDraw, StageFiles(), "a draw with no stage must not write or back up the stage file");
            Assert.AreEqual(beforeDraw, File.ReadAllText(stagePath));
            Assert.AreEqual(resultsBackupsBefore + 1, Directory.GetFiles(directory, "activity-results.yaml.bak.*").Length, "only the draw record is written");

            var created = await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"));
            var filesAfterCreate = StageFiles();
            var cancelled = await ReadJsonAsync(await admin.DeleteAsync("/api/core-lottery/stage/countdown"));
            Assert.AreEqual(created.GetProperty("revision").GetInt64(), cancelled.GetProperty("revision").GetInt64());
            CollectionAssert.AreEqual(filesAfterCreate, StageFiles(), "cancelling a countdown that is not running must not write");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Stage_RevealsAtMostTheTenNewestDrawsNewestFirst()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory);
            using var admin = AdminClient(factory);
            await admin.GetAsync("/api/core-lottery/stage");
            var drawIds = Enumerable.Range(1, CoreLotteryStageRepository.MaxReveals + 1).Select(_ => Guid.NewGuid()).ToArray();
            foreach (var (drawId, index) in drawIds.Select((drawId, index) => (drawId, index)))
                Assert.AreEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/lottery-draw-records", DrawRequest(drawId, $"得獎者 {index}", "合成獎"))).StatusCode);

            var reveals = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("reveals").EnumerateArray().ToArray();
            CollectionAssert.AreEqual(drawIds.Reverse().Take(CoreLotteryStageRepository.MaxReveals).ToArray(),
                reveals.Select(reveal => reveal.GetProperty("drawId").GetGuid()).ToArray());
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    [TestMethod]
    public async Task Stage_SqliteYamlImportMovesTheRevisionSoOverlaysReloadReplacedRecords()
    {
        var directory = CreateTestDirectory();
        try
        {
            await using var factory = CreateFactory(directory, "sqlite");
            using var admin = AdminClient(factory);
            var before = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("revision").GetInt64();

            Assert.AreEqual(HttpStatusCode.OK, (await admin.PostAsync("/api/storage/import-yaml", null)).StatusCode);

            var after = (await ReadJsonAsync(await admin.GetAsync("/api/core-lottery/stage"))).GetProperty("revision").GetInt64();
            Assert.IsTrue(after > before, $"revision {after} after import, {before} before");
        }
        finally
        {
            DeleteDirectory(directory);
        }
    }

    private static CoreLotteryDrawRuleSnapshot SingleEntryRules() => new()
    {
        AlgorithmVersion = "secure-random-index-v1",
        EligibilityPolicyVersion = "not-previously-won-v1",
        GroupWinnerPolicyVersion = "exclude-lottery-group-after-win-v1",
        EligibleEntryCount = 1,
        PrizeSelectionPolicyVersion = "first-remaining-prize-v1",
        PrizeQueue = ["舊輪獎"]
    };

    private static CoreLotteryDrawParticipantSnapshot SingleEntrant() => new()
    {
        ParticipantId = "ticket-winner",
        LotteryGroupId = "group-winner",
        DisplayName = "舊輪得獎者"
    };

    private static async Task<List<HttpResponseMessage>> SendWritesAsync(HttpClient client, Guid stageId) =>
    [
        await client.GetAsync("/api/core-lottery/stage"),
        await client.PutAsJsonAsync("/api/core-lottery/stage/display", new { participantCount = 1, entryCount = 1, currentPrize = "x" }),
        await client.PostAsJsonAsync("/api/core-lottery/stage/countdown", new { seconds = 5 }),
        await client.DeleteAsync("/api/core-lottery/stage/countdown"),
        await client.PostAsync("/api/core-lottery/stage/new-round", null),
        await client.PostAsync("/api/core-lottery/stage/rotate", null)
    ];

    internal static object DrawRequest(Guid id, string winner, string prize) => new
    {
        drawId = id,
        winnerParticipantId = "ticket-winner",
        ruleSnapshot = new
        {
            algorithmVersion = "secure-random-index-v1",
            eligibilityPolicyVersion = "not-previously-won-v1",
            groupWinnerPolicyVersion = "exclude-lottery-group-after-win-v1",
            eligibleEntryCount = 2,
            prizeSelectionPolicyVersion = "first-remaining-prize-v1",
            prizeQueue = new[] { prize, "合成次獎" }
        },
        participants = new object[]
        {
            new
            {
                participantId = "ticket-winner", lotteryGroupId = "group-winner", displayName = winner,
                externalIdentity = new { platform = "youtube", accountId = "synthetic-account-1" }, level = "Gold", group = "Members",
                tags = new[] { "synthetic-entry" }, eligibilityStatus = "eligible"
            },
            new
            {
                participantId = "ticket-candidate-two", lotteryGroupId = "group-two", displayName = "第二合成觀眾",
                externalIdentity = (object?)null, level = "", group = "Guests", tags = Array.Empty<string>(), eligibilityStatus = "eligible"
            }
        },
        apiKey = "synthetic-api-key-should-not-persist"
    };

    internal static string CreateTestDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"easy-lottery-core-stage-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    internal static void DeleteDirectory(string directory)
    {
        if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
    }

    internal static WebApplicationFactory<Program> CreateFactory(string directory, string provider = "yaml") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Directory"] = directory,
                ["Storage:Provider"] = provider,
                ["Storage:ConnectionString"] = $"Data Source={Path.Combine(directory, "core-stage.db")}"
            })));

    internal static HttpClient AdminClient(WebApplicationFactory<Program> factory) =>
        TokenClient(factory, factory.Services.GetRequiredService<ObsSessionTokenService>().IssueAdminToken().Token);

    internal static HttpClient TokenClient(WebApplicationFactory<Program> factory, string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(ObsSessionTokenService.HeaderName, token);
        return client;
    }

    internal static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.RequestUri}: {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }
}
