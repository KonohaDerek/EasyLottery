using EasyLotteryDomain.Models.Config;

namespace EasyLotteryDomainTests.Models.Config;

[TestClass]
public sealed class ChatAnnouncementAttemptHistoryTests
{
    [TestMethod]
    [DataRow("pending", "sending", "sending")]
    [DataRow("pending", "unknown", "unknown")]
    [DataRow("pending", "succeeded", "succeeded")]
    [DataRow("sending", "unknown", "unknown")]
    [DataRow("sending", "failed", "failed")]
    [DataRow("unknown", "succeeded", "succeeded")]
    [DataRow("sending", "pending", "sending")]
    [DataRow("unknown", "sending", "unknown")]
    [DataRow("succeeded", "pending", "succeeded")]
    [DataRow("succeeded", "unknown", "succeeded")]
    [DataRow("succeeded", "failed", "succeeded")]
    [DataRow("failed", "succeeded", "failed")]
    [DataRow("unknown", "unknown", "unknown")]
    public void Merge_KeepsTheFurtherAdvancedStatePerKey(string stored, string incoming, string expected)
    {
        var storedAttempt = Attempt("key-1", stored);
        var incomingAttempt = Attempt("key-1", incoming);

        var merged = ChatAnnouncementAttemptHistory.Merge([storedAttempt], [incomingAttempt]);

        Assert.AreEqual(1, merged.Count);
        Assert.AreEqual(expected, merged[0].Status);
        // On a tie the stored attempt stays, so an equal copy never replaces what callers already hold.
        Assert.AreSame(stored == expected ? storedAttempt : incomingAttempt, merged[0]);
    }

    [TestMethod]
    public void Merge_AddsNewKeysAndKeepsEveryStoredOne()
    {
        var merged = ChatAnnouncementAttemptHistory.Merge(
            [Attempt("key-1", "succeeded"), Attempt("key-2", "pending")],
            [Attempt("key-3", "failed")]);

        CollectionAssert.AreEquivalent(new[] { "key-1", "key-2", "key-3" }, merged.Select(attempt => attempt.IdempotencyKey).ToArray());
    }

    private static ChatAnnouncementAttempt Attempt(string key, string status) =>
        new() { AttemptId = Guid.NewGuid(), IdempotencyKey = key, Status = status };
}
