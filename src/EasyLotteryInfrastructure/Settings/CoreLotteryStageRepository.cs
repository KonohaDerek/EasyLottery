using EasyLotteryDomain.Models.Config;
using EasyLotteryInfrastructure.Storage;
using Microsoft.Extensions.Options;

namespace EasyLotteryInfrastructure.Settings;

/// <summary>
/// The only shape OBS overlays receive: counts, prize, countdown and revealed winners' display names. Never add roster,
/// identity, rule-snapshot or token fields here.
/// </summary>
public sealed record CoreLotteryStageSnapshot(
    Guid StageId,
    long Revision,
    int ParticipantCount,
    int EntryCount,
    string CurrentPrize,
    DateTimeOffset? CountdownEndsAtUtc,
    DateTimeOffset ServerTimeUtc,
    IReadOnlyList<CoreLotteryStageReveal> Reveals);

public sealed record CoreLotteryStageReveal(Guid DrawId, string WinnerDisplayName, string PrizeName, DateTimeOffset RevealedAtUtc);

/// <summary>Persists the core lottery stage through the YAML or SQLite storage provider.</summary>
public sealed class CoreLotteryStageRepository(
    IOptions<StorageProviderOptions> options,
    YamlCoreLotteryStageDocumentRepository yamlStage,
    SqliteConfigStore sqliteStore,
    CoreLotteryDrawHistoryRepository history,
    TimeProvider timeProvider)
{
    public const int MaxReveals = 10;

    /// <summary>Management view; creates the stage on first use.</summary>
    public async Task<CoreLotteryStageSnapshot> GetOrCreateAsync(CancellationToken cancellationToken = default)
    {
        var stage = await LoadAsync(cancellationToken)
            ?? await MutateAsync((_, _) => { }, createIfMissing: true, cancellationToken);
        return await ProjectAsync(stage!, cancellationToken);
    }

    /// <summary>OBS view; null when no stage exists or <paramref name="stageId"/> was rotated away.</summary>
    public async Task<CoreLotteryStageSnapshot?> FindAsync(Guid stageId, CancellationToken cancellationToken = default)
    {
        var stage = await LoadAsync(cancellationToken);
        return stage is not null && stage.StageId == stageId ? await ProjectAsync(stage, cancellationToken) : null;
    }

    public async Task<CoreLotteryStageSnapshot> UpdateDisplayAsync(
        int participantCount, int entryCount, string currentPrize, CancellationToken cancellationToken = default) =>
        await ProjectAsync((await MutateAsync((stage, now) => stage.UpdateDisplay(participantCount, entryCount, currentPrize, now), createIfMissing: true, cancellationToken))!, cancellationToken);

    public async Task<CoreLotteryStageSnapshot> StartCountdownAsync(int seconds, CancellationToken cancellationToken = default) =>
        await ProjectAsync((await MutateAsync((stage, now) => stage.StartCountdown(seconds, now), createIfMissing: true, cancellationToken))!, cancellationToken);

    public async Task<CoreLotteryStageSnapshot> CancelCountdownAsync(CancellationToken cancellationToken = default) =>
        await ProjectAsync((await MutateAsync((stage, now) => stage.CancelCountdown(now), createIfMissing: true, cancellationToken))!, cancellationToken);

    public async Task<CoreLotteryStageSnapshot> StartNewRoundAsync(CancellationToken cancellationToken = default) =>
        await ProjectAsync((await MutateAsync((stage, now) => stage.StartNewRound(now), createIfMissing: true, cancellationToken))!, cancellationToken);

    public async Task<(Guid PreviousStageId, CoreLotteryStageSnapshot Current)> RotateAsync(CancellationToken cancellationToken = default)
    {
        var previousStageId = Guid.Empty;
        var stage = await MutateAsync((stage, now) =>
        {
            previousStageId = stage.StageId;
            stage.Rotate(now);
        }, createIfMissing: true, cancellationToken);
        return (previousStageId, await ProjectAsync(stage!, cancellationToken));
    }

    /// <summary>Called after a draw record is newly saved; does nothing when no overlay stage was ever created.</summary>
    public async Task<CoreLotteryStageSnapshot?> RecordRevealAsync(CancellationToken cancellationToken = default)
    {
        var stage = await MutateAsync((stage, now) => stage.RecordReveal(now), createIfMissing: false, cancellationToken);
        return stage is null ? null : await ProjectAsync(stage, cancellationToken);
    }

    private async Task<CoreLotteryStageSnapshot> ProjectAsync(CoreLotteryStage stage, CancellationToken cancellationToken)
    {
        var records = await history.LoadAllAsync(cancellationToken);
        var reveals = records
            .Where(record => record.DrawnAtUtc >= stage.RoundStartedAtUtc)
            .OrderByDescending(record => record.DrawnAtUtc)
            .ThenByDescending(record => record.DrawId)
            .Take(MaxReveals)
            .Select(record => new CoreLotteryStageReveal(record.DrawId, record.WinnerDisplayName, record.PrizeName, record.DrawnAtUtc))
            .ToArray();
        return new CoreLotteryStageSnapshot(
            stage.StageId,
            stage.Revision,
            stage.ParticipantCount,
            stage.EntryCount,
            stage.CurrentPrize,
            stage.CountdownEndsAtUtc,
            timeProvider.GetUtcNow(),
            reveals);
    }

    private async Task<CoreLotteryStage?> LoadAsync(CancellationToken cancellationToken) =>
        options.Value.NormalizedProvider == "sqlite"
            ? (await sqliteStore.LoadAsync(cancellationToken)).CoreLotteryStage
            : (await yamlStage.ReadAsync(cancellationToken)).Stage;

    private Task<CoreLotteryStage?> MutateAsync(Action<CoreLotteryStage, DateTimeOffset> change, bool createIfMissing, CancellationToken cancellationToken)
    {
        CoreLotteryStage? Apply(CoreLotteryStage? current, Action<CoreLotteryStage> store)
        {
            var now = timeProvider.GetUtcNow();
            if (current is null)
            {
                if (!createIfMissing) return null;
                current = CoreLotteryStage.Create(now);
                store(current);
            }
            change(current, now);
            return current;
        }

        return options.Value.NormalizedProvider == "sqlite"
            ? sqliteStore.MutateSettingsAsync(document => Apply(document.CoreLotteryStage, stage => document.CoreLotteryStage = stage), cancellationToken)
            : yamlStage.MutateAsync(document => Apply(document.Stage, stage => document.Stage = stage), cancellationToken);
    }
}
