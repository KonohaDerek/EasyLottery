using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EasyLotteryDomain.Models.Config;

namespace EasyLotteryDomain.Services;

public sealed record ChatAnnouncementPlatformLimit(string Platform, int MaxLength, bool AllowsLineBreaks);

/// <summary>A template or rendered-text problem. Token is only ever the offending variable name, never a private value.</summary>
public sealed record ChatAnnouncementTemplateError(string Code, string? Token = null);

public sealed record ChatAnnouncementRendering(string Text, string TemplateVersion, IReadOnlyList<ChatAnnouncementTemplateError> Errors);

/// <summary>Renders host templates against a saved core draw with a fixed variable whitelist and per-platform limits.</summary>
public static partial class ChatAnnouncementTemplate
{
    public const string DefaultTemplate = "🎉 恭喜 {{winner}} 抽中「{{prize}}」！";

    public static IReadOnlyList<string> Variables { get; } = ["winner", "prize", "entryCount"];

    public static IReadOnlyList<ChatAnnouncementPlatformLimit> Platforms { get; } =
    [
        new("YouTube", 200, AllowsLineBreaks: false),
        new("Twitch", 500, AllowsLineBreaks: false),
        new("Discord", 2000, AllowsLineBreaks: true),
        new("Mock", 200, AllowsLineBreaks: false)
    ];

    // Manual entry/group IDs shorter than this ("A", "12") would match ordinary words, so they are not treated as identifying.
    private const int MinimumIdentifyingLength = 4;

    public static ChatAnnouncementPlatformLimit? FindPlatform(string? platform) =>
        Platforms.FirstOrDefault(limit => string.Equals(limit.Platform, platform, StringComparison.Ordinal));

    public static string Version(string? template)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(NormalizeLineBreaks(template ?? "")));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    /// <summary>Platform limits count characters, so an emoji or other supplementary character counts once.</summary>
    public static int TextLength(string text) => text.EnumerateRunes().Count();

    public static string IdempotencyKey(Guid drawId, string platform, string destinationId, string templateVersion) =>
        $"{drawId:D}:{platform}:{destinationId}:{templateVersion}";

    /// <param name="secrets">Configured platform credentials that must never appear in the text.</param>
    public static ChatAnnouncementRendering Render(
        string? template,
        CoreLotteryDrawRecord record,
        ChatAnnouncementPlatformLimit limit,
        IEnumerable<string> secrets)
    {
        var normalized = NormalizeLineBreaks(template ?? "");
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["winner"] = record.WinnerDisplayName,
            ["prize"] = record.PrizeName,
            ["entryCount"] = record.RuleSnapshot.EligibleEntryCount.ToString(CultureInfo.InvariantCulture)
        };
        var errors = new List<ChatAnnouncementTemplateError>();
        void Add(ChatAnnouncementTemplateError error)
        {
            if (!errors.Contains(error)) errors.Add(error);
        }

        var text = Placeholder().Replace(normalized, match =>
        {
            var name = match.Groups["name"].Value;
            if (!VariableName().IsMatch(name)) Add(new("malformed_placeholder"));
            else if (values.TryGetValue(name, out var value)) return value;
            else Add(new("unknown_variable", name));
            return match.Value;
        });
        var literal = Placeholder().Replace(normalized, "");
        if (literal.Contains("{{", StringComparison.Ordinal) || literal.Contains("}}", StringComparison.Ordinal))
            Add(new("malformed_placeholder"));

        if (string.IsNullOrWhiteSpace(text)) Add(new("empty_text"));
        if (TextLength(text) > limit.MaxLength) Add(new("too_long"));
        if (!limit.AllowsLineBreaks && text.Contains('\n')) Add(new("line_break_not_allowed"));
        if (text.Any(character => char.IsControl(character) && character != '\n')) Add(new("control_character"));
        if (EmailLike().IsMatch(text) || ContainsAny(text, ExternalIdentifiers(record))
            || ContainsAny(text, EntryIdentifiers(record, values.Values).Where(id => id.Trim().Length >= MinimumIdentifyingLength)))
            Add(new("private_identity"));
        if (ContainsAny(text, secrets)) Add(new("credential"));

        return new ChatAnnouncementRendering(text, Version(normalized), errors);
    }

    private static string NormalizeLineBreaks(string value) => value.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>External account and interaction-source IDs: never public, whatever their length or overlap.</summary>
    private static IEnumerable<string?> ExternalIdentifiers(CoreLotteryDrawRecord record) =>
        (record.Participants ?? []).SelectMany(participant =>
        {
            IEnumerable<string?> ids = [participant.ExternalIdentity?.AccountId];
            if (participant.InteractionSource is { } source)
                ids = ids.Concat(new[] { source.RoundId, source.SnapshotId, source.AudienceProfileId }
                    .SelectMany(id => new[] { id.ToString("D"), id.ToString("N") }));
            return ids;
        });

    /// <summary>Manual entry and group IDs; ones already inside a public value add nothing.</summary>
    private static IEnumerable<string> EntryIdentifiers(CoreLotteryDrawRecord record, IEnumerable<string> publicValues)
    {
        var visible = publicValues.ToArray();
        return (record.Participants ?? [])
            .SelectMany(participant => new[] { participant.ParticipantId, participant.LotteryGroupId })
            .OfType<string>()
            .Where(id => !visible.Any(value => value.Contains(id.Trim(), StringComparison.OrdinalIgnoreCase)));
    }

    private static bool ContainsAny(string text, IEnumerable<string?> values) =>
        values.Any(value => !string.IsNullOrWhiteSpace(value) && text.Contains(value.Trim(), StringComparison.OrdinalIgnoreCase));

    [GeneratedRegex(@"\{\{(?<name>[^{}]*)\}\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,63}$")]
    private static partial Regex VariableName();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9\-]+(\.[A-Za-z0-9\-]+)*\.[A-Za-z]{2,}")]
    private static partial Regex EmailLike();
}
