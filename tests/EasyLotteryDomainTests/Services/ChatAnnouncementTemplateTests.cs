using EasyLotteryDomain.Models.Config;
using EasyLotteryDomain.Services;

namespace EasyLotteryDomainTests.Services;

[TestClass]
public sealed class ChatAnnouncementTemplateTests
{
    private static readonly ChatAnnouncementPlatformLimit YouTube = ChatAnnouncementTemplate.FindPlatform("YouTube")!;
    private static readonly ChatAnnouncementPlatformLimit Discord = ChatAnnouncementTemplate.FindPlatform("Discord")!;

    [TestMethod]
    public void Render_SubstitutesWhitelistedVariablesFromSavedRecord()
    {
        var rendering = ChatAnnouncementTemplate.Render("恭喜 {{winner}} 抽中 {{prize}}（{{entryCount}} 籤）", Record(), YouTube, []);

        Assert.AreEqual("恭喜 合成觀眾 抽中 合成禮盒（2 籤）", rendering.Text);
        Assert.AreEqual(0, rendering.Errors.Count);
    }

    [TestMethod]
    public void Render_DefaultTemplateIsValidForEveryPlatform()
    {
        foreach (var limit in ChatAnnouncementTemplate.Platforms)
        {
            var rendering = ChatAnnouncementTemplate.Render(ChatAnnouncementTemplate.DefaultTemplate, Record(), limit, []);
            Assert.AreEqual("🎉 恭喜 合成觀眾 抽中「合成禮盒」！", rendering.Text, limit.Platform);
            Assert.AreEqual(0, rendering.Errors.Count, limit.Platform);
        }
    }

    [TestMethod]
    public void Render_RejectsUnknownVariableByNameWithoutSubstitutingIt()
    {
        var rendering = ChatAnnouncementTemplate.Render("{{winner}} {{accountId}}", Record(), YouTube, []);

        CollectionAssert.AreEqual(new[] { new ChatAnnouncementTemplateError("unknown_variable", "accountId") }, rendering.Errors.ToArray());
        Assert.IsFalse(rendering.Text.Contains("synthetic-account-1"));
    }

    [TestMethod]
    [DataRow("{{winner")]
    [DataRow("winner}}")]
    [DataRow("{{ winner }}")]
    [DataRow("{{}}")]
    public void Render_RejectsMalformedPlaceholders(string template)
    {
        var rendering = ChatAnnouncementTemplate.Render(template, Record(), YouTube, []);

        Assert.IsTrue(rendering.Errors.Contains(new ChatAnnouncementTemplateError("malformed_placeholder")), template);
    }

    [TestMethod]
    public void Render_AllowsSingleBraces()
    {
        Assert.AreEqual(0, ChatAnnouncementTemplate.Render("{恭喜} {{winner}}", Record(), YouTube, []).Errors.Count);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void Render_RejectsEmptyText(string template)
    {
        Assert.IsTrue(ChatAnnouncementTemplate.Render(template, Record(), YouTube, []).Errors.Contains(new ChatAnnouncementTemplateError("empty_text")));
    }

    [TestMethod]
    public void Render_CountsSupplementaryCharactersOnce()
    {
        var exactly200 = string.Concat(Enumerable.Repeat("🎉", 200));
        Assert.AreEqual(200, ChatAnnouncementTemplate.TextLength(exactly200));
        Assert.AreEqual(0, ChatAnnouncementTemplate.Render(exactly200, Record(), YouTube, []).Errors.Count);
        Assert.IsTrue(ChatAnnouncementTemplate.Render(exactly200 + "🎉", Record(), YouTube, []).Errors.Contains(new ChatAnnouncementTemplateError("too_long")));
    }

    [TestMethod]
    public void Render_EnforcesPlatformLengthLimits()
    {
        var exactly200 = new string('好', 200);
        Assert.AreEqual(0, ChatAnnouncementTemplate.Render(exactly200, Record(), YouTube, []).Errors.Count);
        Assert.IsTrue(ChatAnnouncementTemplate.Render(exactly200 + "!", Record(), YouTube, []).Errors.Contains(new ChatAnnouncementTemplateError("too_long")));
        Assert.AreEqual(0, ChatAnnouncementTemplate.Render(exactly200 + "!", Record(), ChatAnnouncementTemplate.FindPlatform("Twitch")!, []).Errors.Count);
        Assert.AreEqual(0, ChatAnnouncementTemplate.Render(new string('好', 2000), Record(), Discord, []).Errors.Count);
        Assert.IsTrue(ChatAnnouncementTemplate.Render(new string('好', 2001), Record(), Discord, []).Errors.Contains(new ChatAnnouncementTemplateError("too_long")));
    }

    [TestMethod]
    public void Render_LimitAppliesToRenderedTextNotTemplate()
    {
        var record = Record(winner: new string('長', 199));

        Assert.IsTrue(ChatAnnouncementTemplate.Render("恭喜 {{winner}}！", record, YouTube, []).Errors.Contains(new ChatAnnouncementTemplateError("too_long")));
    }

    [TestMethod]
    [DataRow("恭喜\n{{winner}}")]
    [DataRow("恭喜\r\n{{winner}}")]
    [DataRow("恭喜\r{{winner}}")]
    public void Render_LineBreaksOnlyWhereThePlatformAllowsThem(string template)
    {
        Assert.IsTrue(ChatAnnouncementTemplate.Render(template, Record(), YouTube, []).Errors.Contains(new ChatAnnouncementTemplateError("line_break_not_allowed")));
        var discord = ChatAnnouncementTemplate.Render(template, Record(), Discord, []);
        Assert.AreEqual(0, discord.Errors.Count);
        Assert.AreEqual("恭喜\n合成觀眾", discord.Text);
    }

    [TestMethod]
    public void Render_RejectsControlCharactersEvenFromRecordValues()
    {
        Assert.IsTrue(ChatAnnouncementTemplate.Render("恭喜\t{{winner}}", Record(), Discord, []).Errors.Contains(new ChatAnnouncementTemplateError("control_character")));
        Assert.IsTrue(ChatAnnouncementTemplate.Render("恭喜 {{winner}}", Record(winner: "合成\u0007觀眾"), Discord, []).Errors.Contains(new ChatAnnouncementTemplateError("control_character")));
    }

    [TestMethod]
    [DataRow("聯絡 viewer.one@example.com")]
    [DataRow("帳號 synthetic-account-1")]
    [DataRow("籤 ticket-winner")]
    [DataRow("群組 group-two")]
    [DataRow("回合 6f1c0b9e-2a64-4c55-9d70-0d3b1f6a7c21")]
    [DataRow("快照 6F1C0B9E2A644C559D700D3B1F6A7C22")]
    public void Render_RejectsPrivateIdentityWithoutEchoingIt(string template)
    {
        var rendering = ChatAnnouncementTemplate.Render(template, Record(), Discord, []);

        CollectionAssert.AreEqual(new[] { new ChatAnnouncementTemplateError("private_identity") }, rendering.Errors.ToArray());
        Assert.IsTrue(rendering.Errors.All(error => error.Token is null));
    }

    [TestMethod]
    public void Render_PrivateIdentityCatchesDisplayNameThatIsAnEmail()
    {
        Assert.IsTrue(ChatAnnouncementTemplate.Render("恭喜 {{winner}}", Record(winner: "viewer@example.com"), YouTube, []).Errors.Contains(new ChatAnnouncementTemplateError("private_identity")));
    }

    [TestMethod]
    public void Render_IdentifierAlreadyInsidePublicNameIsNotALeak()
    {
        var record = Record(winner: "Alice Chen");
        record.Participants[0].LotteryGroupId = "Alice";

        Assert.AreEqual(0, ChatAnnouncementTemplate.Render("恭喜 {{winner}}", record, YouTube, []).Errors.Count);
    }

    [TestMethod]
    [DataRow("synthetic-account-1", "synthetic-account-1")]
    [DataRow("Alice abc", "abc")]
    [DataRow("合成觀眾", "x7")]
    public void Render_ExternalAccountIdIsRejectedEvenInsideTheWinnerNameOrWhenShort(string winner, string accountId)
    {
        var record = Record(winner: winner);
        record.Participants[0].ExternalIdentity!.AccountId = accountId;

        var rendering = ChatAnnouncementTemplate.Render($"恭喜 {{{{winner}}}} {accountId}", record, YouTube, []);

        CollectionAssert.AreEqual(new[] { new ChatAnnouncementTemplateError("private_identity") }, rendering.Errors.ToArray());
    }

    [TestMethod]
    public void Render_ExternalIdOverlappingAPublicValueIsStillRejected()
    {
        var record = Record();
        record.PrizeName = "synthetic-account-1 簽名卡";

        var rendering = ChatAnnouncementTemplate.Render("恭喜 {{winner}} 抽中 {{prize}}", record, YouTube, []);

        Assert.IsTrue(rendering.Errors.Contains(new ChatAnnouncementTemplateError("private_identity")));
    }

    [TestMethod]
    public void Render_InteractionSourceIdOverlappingAPublicValueIsStillRejected()
    {
        var record = Record(winner: "6f1c0b9e-2a64-4c55-9d70-0d3b1f6a7c22");

        Assert.IsTrue(ChatAnnouncementTemplate.Render("恭喜 {{winner}}", record, YouTube, []).Errors
            .Contains(new ChatAnnouncementTemplateError("private_identity")));
    }

    [TestMethod]
    [DataRow("key sk-synthetic-secret", "sk-synthetic-secret")]
    [DataRow("key k9z", "k9z")]
    public void Render_RejectsConfiguredCredentialsOfAnyLength(string template, string secret)
    {
        var rendering = ChatAnnouncementTemplate.Render(template, Record(), YouTube, [secret, ""]);

        CollectionAssert.AreEqual(new[] { new ChatAnnouncementTemplateError("credential") }, rendering.Errors.ToArray());
    }

    [TestMethod]
    public void Render_CredentialOverlappingAPublicValueIsStillRejected()
    {
        var record = Record();
        record.PrizeName = "sk-synthetic-secret";

        Assert.IsTrue(ChatAnnouncementTemplate.Render("{{prize}}", record, YouTube, ["sk-synthetic-secret"]).Errors
            .Contains(new ChatAnnouncementTemplateError("credential")));
    }

    [TestMethod]
    public void Render_ShortManualEntryIdsAreNotTreatedAsIdentifying()
    {
        var record = Record();
        record.Participants[1].ParticipantId = "A";
        record.Participants[1].LotteryGroupId = "12";

        Assert.AreEqual(0, ChatAnnouncementTemplate.Render("A 恭喜 {{winner}} 12", record, YouTube, []).Errors.Count);
    }

    [TestMethod]
    public void Version_IsFirst16HexOfSha256OverLfNormalizedTemplate()
    {
        Assert.AreEqual("ba7816bf8f01cfea", ChatAnnouncementTemplate.Version("abc"));
        Assert.AreEqual(ChatAnnouncementTemplate.Version("a\nb"), ChatAnnouncementTemplate.Version("a\r\nb"));
        Assert.AreEqual(ChatAnnouncementTemplate.Version("a\nb"), ChatAnnouncementTemplate.Version("a\rb"));
        Assert.AreNotEqual(ChatAnnouncementTemplate.Version("a"), ChatAnnouncementTemplate.Version("b"));
        Assert.AreEqual(ChatAnnouncementTemplate.Version("abc"), ChatAnnouncementTemplate.Render("abc", Record(), YouTube, []).TemplateVersion);
    }

    [TestMethod]
    public void IdempotencyKey_JoinsDrawPlatformDestinationAndVersion()
    {
        var drawId = Guid.Parse("fd366ac8-0dae-4677-a3c6-515b5baf137b");

        Assert.AreEqual("fd366ac8-0dae-4677-a3c6-515b5baf137b:Mock:mock-room:ba7816bf8f01cfea",
            ChatAnnouncementTemplate.IdempotencyKey(drawId, "Mock", "mock-room", "ba7816bf8f01cfea"));
    }

    [TestMethod]
    public void FindPlatform_IsExactCase()
    {
        Assert.IsNull(ChatAnnouncementTemplate.FindPlatform("youtube"));
        Assert.IsNull(ChatAnnouncementTemplate.FindPlatform(null));
        Assert.AreEqual(500, ChatAnnouncementTemplate.FindPlatform("Twitch")!.MaxLength);
    }

    [TestMethod]
    public void Status_TransitionTableAllowsOnlyDesignedMoves()
    {
        string[] all = [ChatAnnouncementStatus.Pending, ChatAnnouncementStatus.Sending, ChatAnnouncementStatus.Succeeded, ChatAnnouncementStatus.Failed, ChatAnnouncementStatus.Unknown];
        var allowed = new HashSet<(string, string)>
        {
            ("pending", "sending"), ("sending", "succeeded"), ("sending", "failed"), ("sending", "unknown"),
            ("unknown", "succeeded"), ("unknown", "failed"), ("unknown", "unknown")
        };
        foreach (var from in all)
            foreach (var to in all)
                Assert.AreEqual(allowed.Contains((from, to)), ChatAnnouncementStatus.CanTransition(from, to), $"{from} -> {to}");
    }

    [TestMethod]
    public void Render_UnknownVariableNamedAfterAPrivateValueIsReportedWithoutItsName()
    {
        var record = Record();
        record.Participants[0].ExternalIdentity!.AccountId = "viewerAcct42";

        var identity = ChatAnnouncementTemplate.Render("恭喜 {{viewerAcct42}}", record, YouTube, []);
        var credential = ChatAnnouncementTemplate.Render("金鑰 {{syntheticKey9}}", Record(), YouTube, ["syntheticKey9"]);

        CollectionAssert.Contains(identity.Errors.ToArray(), new ChatAnnouncementTemplateError("unknown_variable"));
        CollectionAssert.Contains(identity.Errors.ToArray(), new ChatAnnouncementTemplateError("private_identity"));
        CollectionAssert.Contains(credential.Errors.ToArray(), new ChatAnnouncementTemplateError("unknown_variable"));
        CollectionAssert.Contains(credential.Errors.ToArray(), new ChatAnnouncementTemplateError("credential"));
        Assert.IsFalse(identity.Errors.Concat(credential.Errors).Any(error => error.Token is not null));
    }

    [TestMethod]
    public void PreviewDigest_ChangesWithAnyPartOfWhatTheHostConfirms()
    {
        var drawId = Guid.Parse("fd366ac8-0dae-4677-a3c6-515b5baf137b");
        var digest = ChatAnnouncementTemplate.PreviewDigest(drawId, "Mock", "room", "v1", "恭喜 A");

        Assert.AreEqual(digest, ChatAnnouncementTemplate.PreviewDigest(drawId, "Mock", "room", "v1", "恭喜 A"));
        foreach (var other in new[]
        {
            ChatAnnouncementTemplate.PreviewDigest(Guid.NewGuid(), "Mock", "room", "v1", "恭喜 A"),
            ChatAnnouncementTemplate.PreviewDigest(drawId, "YouTube", "room", "v1", "恭喜 A"),
            ChatAnnouncementTemplate.PreviewDigest(drawId, "Mock", "room-2", "v1", "恭喜 A"),
            ChatAnnouncementTemplate.PreviewDigest(drawId, "Mock", "room", "v2", "恭喜 A"),
            ChatAnnouncementTemplate.PreviewDigest(drawId, "Mock", "room", "v1", "恭喜 B")
        })
            Assert.AreNotEqual(digest, other);
    }

    private static CoreLotteryDrawRecord Record(string winner = "合成觀眾") => new()
    {
        DrawId = Guid.Parse("fd366ac8-0dae-4677-a3c6-515b5baf137b"),
        WinnerParticipantId = "ticket-winner",
        WinnerDisplayName = winner,
        PrizeName = "合成禮盒",
        RuleSnapshot = new CoreLotteryDrawRuleSnapshot { EligibleEntryCount = 2, PrizeQueue = ["合成禮盒"] },
        Participants =
        [
            new()
            {
                ParticipantId = "ticket-winner", LotteryGroupId = "group-winner", DisplayName = winner,
                ExternalIdentity = new CoreLotteryDrawExternalIdentity { Platform = "youtube", AccountId = "synthetic-account-1" },
                InteractionSource = new CoreLotteryDrawInteractionSource
                {
                    RoundId = Guid.Parse("6f1c0b9e-2a64-4c55-9d70-0d3b1f6a7c21"),
                    SnapshotId = Guid.Parse("6f1c0b9e-2a64-4c55-9d70-0d3b1f6a7c22"),
                    AudienceProfileId = Guid.Parse("6f1c0b9e-2a64-4c55-9d70-0d3b1f6a7c23")
                }
            },
            new() { ParticipantId = "ticket-two", LotteryGroupId = "group-two", DisplayName = "第二合成觀眾" }
        ]
    };
}
