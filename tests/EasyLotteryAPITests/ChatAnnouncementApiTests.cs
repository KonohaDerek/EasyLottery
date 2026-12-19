using EasyLotteryDomain.Services;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasyLotteryApi.Activities.LotteryDraws.ChatAnnouncements;
using EasyLotteryApi.Security;
using EasyLotteryApplication.Settings;
using EasyLotteryDomain.Models.Interactions;
using EasyLotteryInfrastructure.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace EasyLotteryApiTests;

[TestClass]
public sealed class ChatAnnouncementApiTests
{
    private const string Template = "恭喜 {{winner}} 抽中 {{prize}}！";
    private static readonly Guid DrawId = Guid.Parse("4b7f8f0e-91a3-4c1d-8d2e-5a6b7c8d9e01");

    [TestMethod]
    public async Task Endpoints_RequireAdminAndRejectObsScopedSessions()
    {
        using var directory = new TestDirectory();
        await using var factory = CreateFactory(directory.Path, new ScriptedChatAdapter());
        var attemptId = Guid.NewGuid();
        var obsToken = factory.Services.GetRequiredService<ObsSessionTokenService>()
            .IssueObsToken(ObsResourceKind.Donate, "synthetic-resource", [ObsSessionScope.Read]).Token;

        foreach (var (token, expected) in new[] { ((string?)null, HttpStatusCode.Unauthorized), (obsToken, HttpStatusCode.Forbidden) })
        {
            using var client = factory.CreateClient();
            if (token is not null) AddToken(client, token);
            HttpResponseMessage[] responses =
            [
                await client.GetAsync("/api/chat-announcements/destinations"),
                await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements/preview", Body()),
                await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body()),
                await client.GetAsync($"/api/lottery-draw-records/{DrawId:D}/announcements"),
                await client.PostAsync($"/api/lottery-draw-records/{DrawId:D}/announcements/{attemptId:D}/reconcile", null)
            ];
            foreach (var response in responses)
            {
                Assert.AreEqual(expected, response.StatusCode, response.RequestMessage?.RequestUri?.AbsolutePath);
                response.Dispose();
            }
        }
    }

    [TestMethod]
    public async Task Preview_ReturnsExactTextAndStoresNothing()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);

        using var preview = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements/preview", Body());
        Assert.AreEqual(HttpStatusCode.OK, preview.StatusCode);
        var json = await ReadJsonAsync(preview);
        var version = ExpectedVersion(Template);
        Assert.AreEqual("恭喜 合成觀眾 抽中 合成禮盒！", json.GetProperty("text").GetString());
        Assert.AreEqual("恭喜 合成觀眾 抽中 合成禮盒！".Length, json.GetProperty("length").GetInt32());
        Assert.AreEqual(200, json.GetProperty("maxLength").GetInt32());
        Assert.AreEqual("合成觀眾", json.GetProperty("winnerDisplayName").GetString());
        Assert.AreEqual("合成禮盒", json.GetProperty("prizeName").GetString());
        Assert.AreEqual("Mock", json.GetProperty("platform").GetString());
        Assert.AreEqual("mock-room", json.GetProperty("destinationId").GetString());
        Assert.AreEqual(version, json.GetProperty("templateVersion").GetString());
        Assert.AreEqual($"{DrawId:D}:Mock:mock-room:{version}", json.GetProperty("idempotencyKey").GetString());
        Assert.AreEqual(0, json.GetProperty("errors").GetArrayLength());
        Assert.AreEqual(JsonValueKind.Null, json.GetProperty("blockReason").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, json.GetProperty("existingAttempt").ValueKind);

        Assert.AreEqual(0, adapter.SendCalls);
        Assert.AreEqual(0, await CountAttemptsAsync(client));

        var missing = Guid.NewGuid();
        using var missingPreview = await client.PostAsJsonAsync($"/api/lottery-draw-records/{missing:D}/announcements/preview", Body());
        Assert.AreEqual(HttpStatusCode.NotFound, missingPreview.StatusCode);
        using var missingSend = await client.PostAsJsonAsync($"/api/lottery-draw-records/{missing:D}/announcements", Body());
        Assert.AreEqual(HttpStatusCode.NotFound, missingSend.StatusCode);
        using var missingList = await client.GetAsync($"/api/lottery-draw-records/{missing:D}/announcements");
        Assert.AreEqual(HttpStatusCode.NotFound, missingList.StatusCode);
        Assert.AreEqual(0, adapter.SendCalls);
    }

    [TestMethod]
    public async Task Send_RealPlatformsWithoutAdapterAreBlockedAndStoreNothing()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);

        using var destinations = await client.GetAsync("/api/chat-announcements/destinations");
        var destinationsJson = await ReadJsonAsync(destinations);
        var reasons = destinationsJson.GetProperty("destinations").EnumerateArray()
            .ToDictionary(item => item.GetProperty("platform").GetString()!, item => item.GetProperty("blockReason").GetString());
        CollectionAssert.AreEquivalent(new[] { "YouTube", "Twitch", "Discord", "Mock" }, reasons.Keys.ToArray());
        Assert.AreEqual("adapter_not_implemented", reasons["YouTube"]);
        Assert.AreEqual("adapter_not_implemented", reasons["Twitch"]);
        Assert.AreEqual("adapter_not_implemented", reasons["Discord"]);
        Assert.IsNull(reasons["Mock"]);
        CollectionAssert.AreEqual(new[] { "winner", "prize", "entryCount" },
            destinationsJson.GetProperty("variables").EnumerateArray().Select(item => item.GetString()).ToArray());
        Assert.AreEqual("🎉 恭喜 {{winner}} 抽中「{{prize}}」！", destinationsJson.GetProperty("defaultTemplate").GetString());

        foreach (var platform in new[] { "YouTube", "Twitch", "Discord" })
        {
            using var send = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body(platform, "synthetic-channel"));
            Assert.AreEqual(HttpStatusCode.Conflict, send.StatusCode, platform);
            Assert.AreEqual("adapter_not_implemented", (await ReadJsonAsync(send)).GetProperty("blockReason").GetString(), platform);
        }
        Assert.AreEqual(0, adapter.SendCalls);
        Assert.AreEqual(0, await CountAttemptsAsync(client));
    }

    [TestMethod]
    public async Task Send_RegisteredAdapterIsStillBlockedUntilDestinationConnectionAndPermissionAreReady()
    {
        using var directory = new TestDirectory();
        var youTube = new ScriptedChatAdapter("YouTube");
        var mock = new ScriptedChatAdapter { AllowSend = false };
        await using var factory = CreateFactory(directory.Path, youTube, mock);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var interactions = factory.Services.GetRequiredService<IInteractionsYamlDocumentRepository>();
        var document = await interactions.ReadAsync();
        document.PlatformConnections.Add(new PlatformConnectionSettings
        {
            Platform = "YouTube", ApiKey = "synthetic-youtube-api-key", ChannelScope = "UC-synthetic-channel"
        });
        await interactions.SaveAsync(document);

        using var destinations = await client.GetAsync("/api/chat-announcements/destinations");
        var youTubeDestination = (await ReadJsonAsync(destinations)).GetProperty("destinations").EnumerateArray()
            .Single(item => item.GetProperty("platform").GetString() == "YouTube");
        Assert.AreEqual("UC-synthetic-channel", youTubeDestination.GetProperty("destinationId").GetString());
        Assert.AreEqual("connection_not_verified", youTubeDestination.GetProperty("blockReason").GetString());

        await AssertBlockedAsync(client, Body("YouTube", "UC-synthetic-channel"), "connection_not_verified");
        await AssertBlockedAsync(client, Body("YouTube", "UC-other-channel"), "destination_missing");
        await AssertBlockedAsync(client, Body("Mock", "other-room"), "destination_missing");
        await AssertBlockedAsync(client, Body(), "permission_missing");

        using var leak = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements/preview",
            Body("YouTube", "UC-synthetic-channel", "金鑰 synthetic-youtube-api-key"));
        var leakText = await leak.Content.ReadAsStringAsync();
        Assert.IsTrue(ErrorCodes(JsonDocument.Parse(leakText).RootElement).Contains("credential"));

        Assert.AreEqual(0, youTube.SendCalls + mock.SendCalls);
        Assert.AreEqual(0, await CountAttemptsAsync(client));
    }

    [TestMethod]
    public async Task Send_RejectsInvalidTemplatesWithoutEchoingPrivateValues()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);

        var cases = new (string Template, string Code)[]
        {
            ("恭喜 {{accountId}}", "unknown_variable"),
            ("恭喜 {{winner", "malformed_placeholder"),
            (new string('長', 201), "too_long"),
            ("恭喜\n{{winner}}", "line_break_not_allowed"),
            ("帳號 synthetic-account-1", "private_identity"),
            ("聯絡 viewer@example.com", "private_identity"),
            ("   ", "empty_text")
        };
        foreach (var (template, code) in cases)
        {
            using var send = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body(template: template));
            Assert.AreEqual(HttpStatusCode.BadRequest, send.StatusCode, code);
            var body = await send.Content.ReadAsStringAsync();
            var errors = JsonDocument.Parse(body).RootElement.GetProperty("errors").EnumerateArray().ToArray();
            Assert.IsTrue(errors.Any(error => error.GetProperty("code").GetString() == code), code);
            if (code == "unknown_variable")
                Assert.AreEqual("accountId", errors.Single().GetProperty("token").GetString());
            Assert.IsFalse(body.Contains("synthetic-account-1") || body.Contains("viewer@example.com"), body);
        }

        using var unknownPlatform = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body(platform: "youtube"));
        Assert.AreEqual(HttpStatusCode.BadRequest, unknownPlatform.StatusCode);
        Assert.AreEqual(0, adapter.SendCalls);
        Assert.AreEqual(0, await CountAttemptsAsync(client));
    }

    [TestMethod]
    public async Task Send_ClaimsStalePendingAttemptLeftBeforeTheAdapterCall()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var (stale, _) = await factory.Services.GetRequiredService<ChatAnnouncementAttemptRepository>().GetOrCreatePendingAsync(
            new ChatAnnouncementAttemptDraft(DrawId, "Mock", "mock-room", ExpectedVersion(Template), "恭喜 合成觀眾 抽中 合成禮盒！"));

        using var send = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body());

        Assert.AreEqual(HttpStatusCode.Created, send.StatusCode);
        var attempt = await ReadJsonAsync(send);
        Assert.AreEqual(stale.AttemptId, attempt.GetProperty("attemptId").GetGuid());
        Assert.AreEqual("succeeded", attempt.GetProperty("status").GetString());
        Assert.AreEqual(1, adapter.SendCalls);
        Assert.AreEqual(1, await CountAttemptsAsync(client));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task LegacyFullDocumentSave_KeepsAttemptsWrittenAfterItsLoad(bool sqlite)
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter, sqlite: sqlite);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var store = factory.Services.GetRequiredService<IEasyLotteryConfigStore>();
        var staleSnapshot = await store.LoadAsync();

        await SendAsync(client, Body(), HttpStatusCode.Created);
        await store.SaveAsync(staleSnapshot);

        Assert.AreEqual(1, await CountAttemptsAsync(client));
        await SendAsync(client, Body(), HttpStatusCode.OK);
        Assert.AreEqual(1, adapter.SendCalls);
    }

    [TestMethod]
    public async Task YamlImportIntoSqlite_KeepsAttempts()
    {
        using var directory = new TestDirectory();
        await using (var yamlFactory = CreateFactory(directory.Path, new ScriptedChatAdapter()))
        {
            using var yamlClient = AdminClient(yamlFactory);
            await SaveDrawAsync(yamlClient);
            await SendAsync(yamlClient, Body(), HttpStatusCode.Created);
        }

        await using var factory = CreateFactory(directory.Path, new ScriptedChatAdapter(), sqlite: true);
        using var client = AdminClient(factory);
        using var import = await client.PostAsync("/api/storage/import-yaml", content: null);
        Assert.AreEqual(HttpStatusCode.OK, import.StatusCode);

        Assert.AreEqual(1, await CountAttemptsAsync(client));
    }

    [TestMethod]
    [DataRow("synthetic-account-1", "synthetic-account-1")]
    [DataRow("觀眾 x7", "x7")]
    public async Task Send_WinnerNameHoldingTheirExternalAccountIdIsBlocked(string winnerName, string accountId)
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client, winnerName, accountId);

        using var send = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body());

        Assert.AreEqual(HttpStatusCode.BadRequest, send.StatusCode);
        CollectionAssert.Contains(ErrorCodes(await ReadJsonAsync(send)).ToArray(), "private_identity");
        Assert.AreEqual(0, adapter.SendCalls);
        Assert.AreEqual(0, await CountAttemptsAsync(client));
    }

    [TestMethod]
    public async Task Send_PendingAttemptWithDifferentStoredTextIsAConflictAndNeverSent()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var (stale, _) = await factory.Services.GetRequiredService<ChatAnnouncementAttemptRepository>().GetOrCreatePendingAsync(
            new ChatAnnouncementAttemptDraft(DrawId, "Mock", "mock-room", ExpectedVersion(Template), "恭喜 舊名字 抽中 舊禮盒！"));

        using var send = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body());

        Assert.AreEqual(HttpStatusCode.Conflict, send.StatusCode);
        Assert.AreEqual("pending_text_mismatch", (await ReadJsonAsync(send)).GetProperty("conflictReason").GetString());
        Assert.AreEqual(0, adapter.SendCalls);
        using var list = await client.GetAsync($"/api/lottery-draw-records/{DrawId:D}/announcements");
        var stored = (await ReadJsonAsync(list)).GetProperty("items").EnumerateArray().Single();
        Assert.AreEqual(stale.AttemptId, stored.GetProperty("attemptId").GetGuid());
        Assert.AreEqual("pending", stored.GetProperty("status").GetString());
    }

    [TestMethod]
    [DataRow("恭喜 {{winner}} 抽中 {{prize}}！", "succeeded")]
    [DataRow("逾時 {{winner}}", "unknown")]
    public async Task YamlReimportIntoSqlite_KeepsAttemptsSentAfterTheFirstImport(string template, string status)
    {
        using var directory = new TestDirectory();
        await using (var yamlFactory = CreateFactory(directory.Path, new ScriptedChatAdapter()))
            await SaveDrawAsync(AdminClient(yamlFactory));

        var adapter = new ScriptedChatAdapter
        {
            OnSend = async (message, cancellationToken) =>
            {
                if (message.Text.Contains("逾時")) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return new ChatAnnouncementDeliveryResult.Delivered("provider-message-1");
            }
        };
        await using var factory = CreateFactory(directory.Path, adapter, sqlite: true, sendTimeoutSeconds: 0.5);
        using var client = AdminClient(factory);
        using (var import = await client.PostAsync("/api/storage/import-yaml", content: null))
            Assert.AreEqual(HttpStatusCode.OK, import.StatusCode);
        var sent = await SendAsync(client, Body(template: template), HttpStatusCode.Created);
        Assert.AreEqual(status, sent.GetProperty("status").GetString());

        using (var reimport = await client.PostAsync("/api/storage/import-yaml", content: null))
            Assert.AreEqual(HttpStatusCode.OK, reimport.StatusCode);

        var resent = await SendAsync(client, Body(template: template), HttpStatusCode.OK);
        Assert.AreEqual(sent.GetProperty("attemptId").GetGuid(), resent.GetProperty("attemptId").GetGuid());
        Assert.AreEqual(status, resent.GetProperty("status").GetString());
        Assert.AreEqual(1, adapter.SendCalls);
        Assert.AreEqual(1, await CountAttemptsAsync(client));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SettingsBackupRestore_KeepsAttemptsSentAfterTheBackup(bool sqlite)
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter, sqlite: sqlite);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var settings = factory.Services.GetRequiredService<IEasyLotteryConfigRepository>();
        await settings.UpdateAsync(_ => 0, CancellationToken.None);
        var backupId = settings.ListBackups().First().Id;

        var sent = await SendAsync(client, Body(), HttpStatusCode.Created);
        using (var restore = await client.PostAsync($"/api/settings/backups/{Uri.EscapeDataString(backupId)}/restore", null))
            Assert.AreEqual(HttpStatusCode.NoContent, restore.StatusCode);

        var resent = await SendAsync(client, Body(), HttpStatusCode.OK);
        Assert.AreEqual(sent.GetProperty("attemptId").GetGuid(), resent.GetProperty("attemptId").GetGuid());
        Assert.AreEqual("succeeded", resent.GetProperty("status").GetString());
        Assert.AreEqual(1, adapter.SendCalls);
    }

    [TestMethod]
    [DataRow("attempts-read")]
    [DataRow("staged")]
    [DataRow("replaced")]
    public async Task SqliteRestore_HoldsOffASendThatStartsWhileItRuns(string step)
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter, sqlite: true);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var settings = factory.Services.GetRequiredService<IEasyLotteryConfigRepository>();
        await settings.UpdateAsync(_ => 0, CancellationToken.None);
        var backupId = settings.ListBackups().First().Id;
        var store = factory.Services.GetRequiredService<SqliteConfigStore>();
        Task<JsonElement>? concurrentSend = null;
        store.RestoreCheckpoint = async current =>
        {
            if (current != step || concurrentSend is not null) return;
            concurrentSend = SendAsync(client, Body(), HttpStatusCode.Created, HttpStatusCode.OK);
            // The send either finishes without writing or waits on the store's write gate; never write meanwhile.
            await WaitUntilAsync(() => concurrentSend.IsCompleted || store.WaitingWriters > 0);
        };

        await settings.RestoreBackupAsync(backupId, CancellationToken.None);
        var first = await concurrentSend!;
        var again = await SendAsync(client, Body(), HttpStatusCode.OK);

        Assert.AreEqual(first.GetProperty("attemptId").GetGuid(), again.GetProperty("attemptId").GetGuid());
        Assert.AreEqual(1, adapter.SendCalls);
        Assert.AreEqual(1, await CountAttemptsAsync(client));
    }

    [TestMethod]
    [DataRow(false, "cancel")]
    [DataRow(false, "fail")]
    [DataRow(true, "cancel")]
    [DataRow(true, "fail")]
    public async Task Restore_StoppedBeforeTheSwapLeavesLiveDataAndAttemptsUntouched(bool sqlite, string failure)
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter, sqlite: sqlite);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var settings = factory.Services.GetRequiredService<IEasyLotteryConfigRepository>();
        await settings.UpdateAsync(document => document.SystemSettings.ResultNotificationEmail = "before@example.test", CancellationToken.None);
        // Each update first backs up the state it replaces, so the newest backup holds "before".
        await settings.UpdateAsync(document => document.SystemSettings.ResultNotificationEmail = "after@example.test", CancellationToken.None);
        var backupId = settings.ListBackups().First().Id;
        var sent = await SendAsync(client, Body(), HttpStatusCode.Created);
        using var cancellation = new CancellationTokenSource();
        SetRestoreCheckpoint(factory, sqlite, step =>
        {
            if (step != "staged") return Task.CompletedTask;
            if (failure == "fail") throw new IOException("synthetic disk full");
            cancellation.Cancel();
            return Task.CompletedTask;
        });

        var thrown = await Assert.ThrowsExactlyAsync<Exception>(async () =>
        {
            try { await settings.RestoreBackupAsync(backupId, cancellation.Token); }
            catch (Exception exception) { throw new Exception("restore stopped", exception); }
        });

        Assert.IsInstanceOfType(thrown.InnerException, failure == "fail" ? typeof(IOException) : typeof(OperationCanceledException));
        Assert.AreEqual("after@example.test", (await settings.ReadAsync(CancellationToken.None)).SystemSettings.ResultNotificationEmail);
        var resent = await SendAsync(client, Body(), HttpStatusCode.OK);
        Assert.AreEqual(sent.GetProperty("attemptId").GetGuid(), resent.GetProperty("attemptId").GetGuid());
        Assert.AreEqual(1, adapter.SendCalls);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Restore_CancelledAfterTheSwapStillFinishesWithAttempts(bool sqlite)
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter, sqlite: sqlite);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var settings = factory.Services.GetRequiredService<IEasyLotteryConfigRepository>();
        await settings.UpdateAsync(document => document.SystemSettings.ResultNotificationEmail = "before@example.test", CancellationToken.None);
        // Each update first backs up the state it replaces, so the newest backup holds "before".
        await settings.UpdateAsync(document => document.SystemSettings.ResultNotificationEmail = "after@example.test", CancellationToken.None);
        var backupId = settings.ListBackups().First().Id;
        var sent = await SendAsync(client, Body(), HttpStatusCode.Created);
        using var cancellation = new CancellationTokenSource();
        SetRestoreCheckpoint(factory, sqlite, step =>
        {
            if (step == "replaced") cancellation.Cancel();
            return Task.CompletedTask;
        });

        await settings.RestoreBackupAsync(backupId, cancellation.Token);

        Assert.AreEqual("before@example.test", (await settings.ReadAsync(CancellationToken.None)).SystemSettings.ResultNotificationEmail);
        var resent = await SendAsync(client, Body(), HttpStatusCode.OK);
        Assert.AreEqual(sent.GetProperty("attemptId").GetGuid(), resent.GetProperty("attemptId").GetGuid());
        Assert.AreEqual(1, adapter.SendCalls);
    }

    [TestMethod]
    public async Task YamlPendingTransactionRecovery_KeepsAttemptsSentAfterTheMarker()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var settings = factory.Services.GetRequiredService<IEasyLotteryConfigRepository>();
        await settings.UpdateAsync(_ => 0, CancellationToken.None);
        // A full settings save cancelled after writing its marker leaves it behind, pointing at the pre-save set.
        await File.WriteAllTextAsync(Path.Combine(directory.Path, "config-backups", "pending-transaction"), settings.ListBackups().First().Id);

        var sent = await SendAsync(client, Body(), HttpStatusCode.Created);
        await settings.ReadAsync(CancellationToken.None);
        var resent = await SendAsync(client, Body(), HttpStatusCode.OK);

        Assert.IsFalse(File.Exists(Path.Combine(directory.Path, "config-backups", "pending-transaction")));
        Assert.AreEqual(sent.GetProperty("attemptId").GetGuid(), resent.GetProperty("attemptId").GetGuid());
        Assert.AreEqual(1, adapter.SendCalls);
    }

    [TestMethod]
    public async Task MockAdapter_IsNeverRegisteredOutsideDevelopmentEvenWithTheFlag()
    {
        using var directory = new TestDirectory();
        await using var factory = CreateFactory(directory.Path, enableMockAdapter: true, environment: "Production");

        Assert.AreEqual(0, factory.Services.GetServices<IChatAnnouncementAdapter>().Count());
    }

    [TestMethod]
    public async Task Reconcile_WaitsForAnInFlightSendButRecoversAStrandedOne()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter { ReconcileResult = new ChatAnnouncementDeliveryResult.Delivered("provider-message-1") };
        await using var factory = CreateFactory(directory.Path, adapter, sendTimeoutSeconds: 0.5, reconcileGraceSeconds: 1);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        var repository = factory.Services.GetRequiredService<ChatAnnouncementAttemptRepository>();
        var (sending, _) = await repository.GetOrCreatePendingAsync(
            new ChatAnnouncementAttemptDraft(DrawId, "Mock", "mock-room", ExpectedVersion(Template), "恭喜 合成觀眾 抽中 合成禮盒！"));
        Assert.IsTrue(await repository.TryClaimAsync(sending.AttemptId));
        var path = $"/api/lottery-draw-records/{DrawId:D}/announcements/{sending.AttemptId:D}/reconcile";

        using var inFlight = await client.PostAsync(path, null);
        Assert.AreEqual(HttpStatusCode.Conflict, inFlight.StatusCode);
        // Past the send timeout but inside the grace period, the original adapter call may still be answering.
        await Task.Delay(TimeSpan.FromSeconds(0.8));
        using var withinGrace = await client.PostAsync(path, null);
        Assert.AreEqual(HttpStatusCode.Conflict, withinGrace.StatusCode);
        Assert.AreEqual(0, adapter.ReconcileCalls);

        await Task.Delay(TimeSpan.FromSeconds(1));
        using var stranded = await client.PostAsync(path, null);
        Assert.AreEqual(HttpStatusCode.OK, stranded.StatusCode);
        Assert.AreEqual("succeeded", (await ReadJsonAsync(stranded)).GetProperty("status").GetString());
        Assert.AreEqual(0, adapter.SendCalls);
    }

    [TestMethod]
    public async Task Reconcile_RequiresAnUnsettledAttemptOfThisDraw()
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter();
        await using var factory = CreateFactory(directory.Path, adapter);
        using var client = AdminClient(factory);
        await SaveDrawAsync(client);
        using var send = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body());
        var attemptId = (await ReadJsonAsync(send)).GetProperty("attemptId").GetGuid();

        using var settled = await client.PostAsync($"/api/lottery-draw-records/{DrawId:D}/announcements/{attemptId:D}/reconcile", null);
        Assert.AreEqual(HttpStatusCode.Conflict, settled.StatusCode);
        using var otherDraw = await client.PostAsync($"/api/lottery-draw-records/{Guid.NewGuid():D}/announcements/{attemptId:D}/reconcile", null);
        Assert.AreEqual(HttpStatusCode.NotFound, otherDraw.StatusCode);
        using var missing = await client.PostAsync($"/api/lottery-draw-records/{DrawId:D}/announcements/{Guid.NewGuid():D}/reconcile", null);
        Assert.AreEqual(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.AreEqual(0, adapter.ReconcileCalls);
    }

    [TestMethod]
    public Task CoreFlow_OnYamlStorage() => RunCoreFlowAsync(sqlite: false);

    [TestMethod]
    public Task CoreFlow_OnSqliteStorage() => RunCoreFlowAsync(sqlite: true);

    [TestMethod]
    public async Task MockAdapter_IsListedAndSendableOnlyWhenTheDevelopmentFlagIsOn()
    {
        using var directory = new TestDirectory();
        await using (var withoutFlag = CreateFactory(directory.Path))
        {
            using var client = AdminClient(withoutFlag);
            await SaveDrawAsync(client);
            using var destinations = await client.GetAsync("/api/chat-announcements/destinations");
            Assert.IsFalse((await ReadJsonAsync(destinations)).GetProperty("destinations").EnumerateArray()
                .Any(item => item.GetProperty("platform").GetString() == "Mock"));
            await AssertBlockedAsync(client, Body(), "adapter_not_implemented");
        }

        await using var withFlag = CreateFactory(directory.Path, enableMockAdapter: true);
        using var admin = AdminClient(withFlag);
        using var listed = await admin.GetAsync("/api/chat-announcements/destinations");
        var mock = (await ReadJsonAsync(listed)).GetProperty("destinations").EnumerateArray()
            .Single(item => item.GetProperty("platform").GetString() == "Mock");
        Assert.AreEqual("mock-room", mock.GetProperty("destinationId").GetString());
        Assert.AreEqual(JsonValueKind.Null, mock.GetProperty("blockReason").ValueKind);

        var delivered = await SendAsync(admin, Body(template: "恭喜 {{winner}}"), HttpStatusCode.Created);
        Assert.AreEqual("succeeded", delivered.GetProperty("status").GetString());
        var rejected = await SendAsync(admin, Body(template: "恭喜 {{winner}} [mock:fail]"), HttpStatusCode.Created);
        Assert.AreEqual("failed", rejected.GetProperty("status").GetString());
        Assert.AreEqual("mock_rejected", rejected.GetProperty("reasonCode").GetString());
        var timedOut = await SendAsync(admin, Body(template: "恭喜 {{winner}} [mock:timeout]"), HttpStatusCode.Created);
        Assert.AreEqual("unknown", timedOut.GetProperty("status").GetString());
        using var reconcile = await admin.PostAsync(
            $"/api/lottery-draw-records/{DrawId:D}/announcements/{timedOut.GetProperty("attemptId").GetGuid():D}/reconcile", null);
        Assert.AreEqual("succeeded", (await ReadJsonAsync(reconcile)).GetProperty("status").GetString());
    }

    /// <summary>
    /// The end-to-end contract on one storage provider: concurrent idempotency, rejection, timeout without resend,
    /// reconciliation, persistence across a restart, and an untouched draw record.
    /// </summary>
    private static async Task RunCoreFlowAsync(bool sqlite)
    {
        using var directory = new TestDirectory();
        var adapter = new ScriptedChatAdapter
        {
            OnSend = async (message, cancellationToken) =>
            {
                if (message.Text.Contains("拒絕")) return new ChatAnnouncementDeliveryResult.Rejected("synthetic_rejected");
                if (message.Text.Contains("逾時")) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                if (message.Text.Contains("例外")) throw new InvalidOperationException("synthetic adapter failure");
                await Task.Delay(300, cancellationToken);
                return new ChatAnnouncementDeliveryResult.Delivered("provider-message-1");
            }
        };
        string recordBefore;
        await using (var factory = CreateFactory(directory.Path, adapter, sqlite: sqlite, sendTimeoutSeconds: 0.5))
        {
            using var client = AdminClient(factory);
            await SaveDrawAsync(client);
            recordBefore = await ReadRecordAsync(client);

            var concurrent = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
            {
                using var response = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", Body());
                return (response.StatusCode, Json: await ReadJsonAsync(response));
            }));
            Assert.AreEqual(1, adapter.SendCalls);
            Assert.AreEqual(1, concurrent.Count(response => response.StatusCode == HttpStatusCode.Created));
            Assert.IsTrue(concurrent.All(response => response.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK));
            Assert.AreEqual(1, concurrent.Select(response => response.Json.GetProperty("attemptId").GetGuid()).Distinct().Count());
            var winner = concurrent.Single(response => response.StatusCode == HttpStatusCode.Created).Json;
            Assert.AreEqual("succeeded", winner.GetProperty("status").GetString());
            Assert.AreEqual("provider-message-1", winner.GetProperty("providerMessageId").GetString());
            Assert.AreEqual("恭喜 合成觀眾 抽中 合成禮盒！", winner.GetProperty("text").GetString());

            var rejected = await SendAsync(client, Body(template: "拒絕 {{winner}}"), HttpStatusCode.Created);
            Assert.AreEqual("failed", rejected.GetProperty("status").GetString());
            Assert.AreEqual("synthetic_rejected", rejected.GetProperty("reasonCode").GetString());
            var rejectedAgain = await SendAsync(client, Body(template: "拒絕 {{winner}}"), HttpStatusCode.OK);
            Assert.AreEqual(rejected.GetProperty("attemptId").GetGuid(), rejectedAgain.GetProperty("attemptId").GetGuid());
            Assert.AreEqual(2, adapter.SendCalls);

            var thrown = await SendAsync(client, Body(template: "例外 {{winner}}"), HttpStatusCode.Created);
            Assert.AreEqual("unknown", thrown.GetProperty("status").GetString());
            Assert.AreEqual("adapter_error", thrown.GetProperty("reasonCode").GetString());
            Assert.AreEqual(3, adapter.SendCalls);

            var timedOut = await SendAsync(client, Body(template: "逾時 {{winner}}"), HttpStatusCode.Created);
            Assert.AreEqual("unknown", timedOut.GetProperty("status").GetString());
            Assert.AreEqual("timeout", timedOut.GetProperty("reasonCode").GetString());
            var resent = await SendAsync(client, Body(template: "逾時 {{winner}}"), HttpStatusCode.OK);
            Assert.AreEqual(timedOut.GetProperty("attemptId").GetGuid(), resent.GetProperty("attemptId").GetGuid());
            Assert.AreEqual("unknown", resent.GetProperty("status").GetString());
            Assert.AreEqual(4, adapter.SendCalls);

            var reconcileUrl = $"/api/lottery-draw-records/{DrawId:D}/announcements/{timedOut.GetProperty("attemptId").GetGuid():D}/reconcile";
            using (var unresolved = await client.PostAsync(reconcileUrl, null))
            {
                var json = await ReadJsonAsync(unresolved);
                Assert.AreEqual(HttpStatusCode.OK, unresolved.StatusCode);
                Assert.AreEqual("unknown", json.GetProperty("status").GetString());
                Assert.AreEqual("timeout", json.GetProperty("reasonCode").GetString());
                Assert.AreEqual("reconcile_unresolved", json.GetProperty("reconcileReasonCode").GetString());
            }
            adapter.ReconcileResult = new ChatAnnouncementDeliveryResult.Delivered("provider-message-late");
            using (var resolved = await client.PostAsync(reconcileUrl, null))
            {
                var json = await ReadJsonAsync(resolved);
                Assert.AreEqual("succeeded", json.GetProperty("status").GetString());
                Assert.AreEqual("provider-message-late", json.GetProperty("providerMessageId").GetString());
                Assert.AreEqual(JsonValueKind.Null, json.GetProperty("reasonCode").ValueKind);
            }
            using (var settled = await client.PostAsync(reconcileUrl, null))
                Assert.AreEqual(HttpStatusCode.Conflict, settled.StatusCode);
            Assert.AreEqual(2, adapter.ReconcileCalls);
            Assert.AreEqual(4, adapter.SendCalls);

            Assert.AreEqual(recordBefore, await ReadRecordAsync(client));
        }

        await using var restarted = CreateFactory(directory.Path, adapter, sqlite: sqlite);
        using var reloaded = AdminClient(restarted);
        using var list = await reloaded.GetAsync($"/api/lottery-draw-records/{DrawId:D}/announcements");
        var items = (await ReadJsonAsync(list)).GetProperty("items").EnumerateArray().ToArray();
        Assert.AreEqual(4, items.Length);
        CollectionAssert.AreEquivalent(new[] { "succeeded", "failed", "unknown", "succeeded" },
            items.Select(item => item.GetProperty("status").GetString()).ToArray());
        Assert.IsTrue(items.Zip(items.Skip(1)).All(pair =>
            pair.First.GetProperty("createdAtUtc").GetDateTimeOffset() >= pair.Second.GetProperty("createdAtUtc").GetDateTimeOffset()));
        Assert.IsTrue(items.All(item => item.GetProperty("platform").GetString() == "Mock"
            && item.GetProperty("destinationId").GetString() == "mock-room"
            && item.GetProperty("drawId").GetGuid() == DrawId));
        Assert.AreEqual(recordBefore, await ReadRecordAsync(reloaded));
    }

    private static async Task AssertBlockedAsync(HttpClient client, object body, string blockReason)
    {
        using var send = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", body);
        Assert.AreEqual(HttpStatusCode.Conflict, send.StatusCode, blockReason);
        Assert.AreEqual(blockReason, (await ReadJsonAsync(send)).GetProperty("blockReason").GetString());
    }

    private static async Task<JsonElement> SendAsync(HttpClient client, object body, params HttpStatusCode[] expected)
    {
        using var response = await client.PostAsJsonAsync($"/api/lottery-draw-records/{DrawId:D}/announcements", body);
        var json = await ReadJsonAsync(response);
        Assert.IsTrue(expected.Contains(response.StatusCode), $"{response.StatusCode}: {json}");
        return json;
    }

    private static void SetRestoreCheckpoint(WebApplicationFactory<Program> factory, bool sqlite, Func<string, Task> checkpoint)
    {
        if (sqlite) factory.Services.GetRequiredService<SqliteConfigStore>().RestoreCheckpoint = checkpoint;
        else factory.Services.GetRequiredService<SettingsFileStore>().RestoreCheckpoint = checkpoint;
    }

    /// <summary>Waits for a condition another request makes true; the bound only stops a broken run from hanging.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Condition was not reached.");
            await Task.Delay(5);
        }
    }

    private static async Task<int> CountAttemptsAsync(HttpClient client)
    {
        using var list = await client.GetAsync($"/api/lottery-draw-records/{DrawId:D}/announcements");
        Assert.AreEqual(HttpStatusCode.OK, list.StatusCode);
        return (await ReadJsonAsync(list)).GetProperty("items").GetArrayLength();
    }

    private static async Task<string> ReadRecordAsync(HttpClient client)
    {
        using var summary = await client.GetAsync($"/api/lottery-draw-records/{DrawId:D}/summary");
        using var participants = await client.GetAsync($"/api/lottery-draw-records/{DrawId:D}/participants?pageSize=100");
        return await summary.Content.ReadAsStringAsync() + "\n" + await participants.Content.ReadAsStringAsync();
    }

    private static IEnumerable<string?> ErrorCodes(JsonElement json) =>
        json.GetProperty("errors").EnumerateArray().Select(error => error.GetProperty("code").GetString());

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static string ExpectedVersion(string template) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(template.Replace("\r\n", "\n"))))[..16].ToLowerInvariant();

    private static object Body(string platform = "Mock", string destinationId = "mock-room", string template = Template) =>
        new { platform, destinationId, template };

    private static async Task SaveDrawAsync(HttpClient client, string winnerName = "合成觀眾", string accountId = "synthetic-account-1")
    {
        using var saved = await client.PostAsJsonAsync("/api/lottery-draw-records", new
        {
            drawId = DrawId,
            winnerParticipantId = "ticket-winner",
            ruleSnapshot = new
            {
                algorithmVersion = "secure-random-index-v1",
                eligibilityPolicyVersion = "not-previously-won-v1",
                groupWinnerPolicyVersion = "exclude-lottery-group-after-win-v1",
                eligibleEntryCount = 2,
                prizeSelectionPolicyVersion = "first-remaining-prize-v1",
                prizeQueue = new[] { "合成禮盒", "合成次獎" }
            },
            participants = new object[]
            {
                new
                {
                    participantId = "ticket-winner", lotteryGroupId = "group-winner", displayName = winnerName,
                    externalIdentity = new { platform = "youtube", accountId }, level = "Gold", group = "Members",
                    tags = new[] { "synthetic-entry" }, eligibilityStatus = "eligible"
                },
                new
                {
                    participantId = "ticket-candidate-two", lotteryGroupId = "group-two", displayName = "第二合成觀眾",
                    externalIdentity = (object?)null, level = "Silver", group = "Guests", tags = Array.Empty<string>(), eligibilityStatus = "eligible"
                }
            }
        });
        Assert.AreEqual(HttpStatusCode.Created, saved.StatusCode);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        string directory,
        ScriptedChatAdapter? adapter = null,
        ScriptedChatAdapter? secondAdapter = null,
        bool sqlite = false,
        double sendTimeoutSeconds = 5,
        bool enableMockAdapter = false,
        double? reconcileGraceSeconds = null,
        string? environment = null) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            if (environment is not null) builder.UseEnvironment(environment);
            builder.UseSetting("Storage:Directory", directory);
            if (reconcileGraceSeconds is { } grace)
                builder.UseSetting("ChatAnnouncements:ReconcileGraceSeconds", grace.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (sqlite)
            {
                builder.UseSetting("Storage:Provider", "sqlite");
                builder.UseSetting("Storage:ConnectionString", $"Data Source={Path.Combine(directory, "chat-announcements.db")}");
            }
            builder.UseSetting("ChatAnnouncements:SendTimeoutSeconds", sendTimeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            builder.UseSetting("Testing:EnableAdminSessionToken", "true");
            builder.UseSetting("Testing:SensitivePermitLimit", "1000");
            builder.UseSetting("Testing:EnableMockChatAnnouncementAdapter", enableMockAdapter ? "true" : "false");
            builder.ConfigureTestServices(services =>
            {
                foreach (var registered in new[] { adapter, secondAdapter }.OfType<ScriptedChatAdapter>())
                    services.AddSingleton<IChatAnnouncementAdapter>(registered);
            });
        });

    private static HttpClient AdminClient(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        AddToken(client, factory.Services.GetRequiredService<ObsSessionTokenService>().IssueAdminToken().Token);
        return client;
    }

    private static void AddToken(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Add(ObsSessionTokenService.HeaderName, token);

    /// <summary>Contract adapter: counts calls and answers however the test scripts it. Never leaves the process.</summary>
    private sealed class ScriptedChatAdapter(string platform = "Mock") : IChatAnnouncementAdapter
    {
        private int _sendCalls;
        private int _reconcileCalls;

        public string Platform => platform;
        public bool AllowSend { get; init; } = true;
        public int SendCalls => Volatile.Read(ref _sendCalls);
        public int ReconcileCalls => Volatile.Read(ref _reconcileCalls);
        public ChatAnnouncementDeliveryResult? ReconcileResult { get; set; }

        public Func<ChatAnnouncementMessage, CancellationToken, Task<ChatAnnouncementDeliveryResult>> OnSend { get; init; } =
            (_, _) => Task.FromResult<ChatAnnouncementDeliveryResult>(new ChatAnnouncementDeliveryResult.Delivered("provider-message-1"));

        public bool CanSend(string destinationId) => AllowSend;

        public Task<ChatAnnouncementDeliveryResult> SendAsync(ChatAnnouncementMessage message, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _sendCalls);
            return OnSend(message, cancellationToken);
        }

        public Task<ChatAnnouncementDeliveryResult?> ReconcileAsync(ChatAnnouncementMessage message, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _reconcileCalls);
            return Task.FromResult(ReconcileResult);
        }
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"easy-lottery-chat-announcement-{Guid.NewGuid():N}");

        public TestDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
