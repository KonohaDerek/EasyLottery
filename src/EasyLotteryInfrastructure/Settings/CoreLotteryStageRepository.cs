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
        var state = await LoadAsync(cancellationToken);
        return state.Stage is null
            ? await MutateAndProjectAsync((_, _) => { }, cancellationToken)
            : await ProjectAsync(state.Stage, state.Records, cancellationToken);
    }

    /// <summary>OBS view; null when no stage exists or <paramref name="stageId"/> was rotated away.</summary>
    public async Task<CoreLotteryStageSnapshot?> FindAsync(Guid stageId, CancellationToken cancellationToken = default)
    {
        var state = await LoadAsync(cancellationToken);
        return state.Stage is not null && state.Stage.StageId == stageId
            ? await ProjectAsync(state.Stage, state.Records, cancellationToken)
            : null;
    }

    /// <summary>Repeated syncs of unchanged values skip the write, so they do not rotate backups or rewrite the SQLite document.</summary>
    public async Task<CoreLotteryStageSnapshot> UpdateDisplayAsync(
        int participantCount, int entryCount, string currentPrize, CancellationToken cancellationToken = default)
    {
        var state = await LoadAsync(cancellationToken);
        if (state.Stage is { } stage && stage.ParticipantCount == participantCount && stage.EntryCount == entryCount && stage.CurrentPrize == currentPrize)
            return await ProjectAsync(stage, state.Records, cancellationToken);
        return await MutateAndProjectAsync((stage, now) => stage.UpdateDisplay(participantCount, entryCount, currentPrize, now), cancellationToken);
    }

    public Task<CoreLotteryStageSnapshot> StartCountdownAsync(int seconds, CancellationToken cancellationToken = default) =>
        MutateAndProjectAsync((stage, now) => stage.StartCountdown(seconds, now), cancellationToken);

    public Task<CoreLotteryStageSnapshot> CancelCountdownAsync(CancellationToken cancellationToken = default) =>
        MutateAndProjectAsync((stage, now) => stage.CancelCountdown(now), cancellationToken);

    public Task<CoreLotteryStageSnapshot> StartNewRoundAsync(CancellationToken cancellationToken = default) =>
        MutateAndProjectAsync((stage, now) => stage.StartNewRound(now), cancellationToken);

    public async Task<(Guid PreviousStageId, CoreLotteryStageSnapshot Current)> RotateAsync(CancellationToken cancellationToken = default)
    {
        var previousStageId = Guid.Empty;
        var current = await MutateAndProjectAsync((stage, now) =>
        {
            previousStageId = stage.StageId;
            stage.Rotate(now);
        }, cancellationToken);
        return (previousStageId, current);
    }

    /// <summary>Called after a draw record is newly saved; does nothing when no overlay stage was ever created.</summary>
    public async Task<CoreLotteryStageSnapshot?> RecordRevealAsync(CancellationToken cancellationToken = default)
    {
        var state = await MutateAsync((stage, now) => stage.RecordReveal(now), createIfMissing: false, cancellationToken);
        return state.Stage is null ? null : await ProjectAsync(state.Stage, state.Records, cancellationToken);
    }

    private async Task<CoreLotteryStageSnapshot> MutateAndProjectAsync(Action<CoreLotteryStage, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        var state = await MutateAsync(change, createIfMissing: true, cancellationToken);
        return await ProjectAsync(state.Stage!, state.Records, cancellationToken);
    }

    /// <param name="records">Draw records read together with the stage (SQLite); null loads them from history (YAML).</param>
    private async Task<CoreLotteryStageSnapshot> ProjectAsync(
        CoreLotteryStage stage, IReadOnlyList<CoreLotteryDrawRecord>? records, CancellationToken cancellationToken)
    {
        records ??= await history.LoadAllAsync(cancellationToken);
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

    private bool UsesSqlite => options.Value.NormalizedProvider == "sqlite";

    private async Task<StageState> LoadAsync(CancellationToken cancellationToken)
    {
        if (!UsesSqlite) return new StageState((await yamlStage.ReadAsync(cancellationToken)).Stage, null);
        var document = await sqliteStore.LoadAsync(cancellationToken);
        return new StageState(document.CoreLotteryStage, document.CoreLotteryDrawRecords ?? []);
    }

    private Task<StageState> MutateAsync(Action<CoreLotteryStage, DateTimeOffset> change, bool createIfMissing, CancellationToken cancellationToken)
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

        return UsesSqlite
            ? sqliteStore.MutateSettingsAsync(document => new StageState(
                Apply(document.CoreLotteryStage, stage => document.CoreLotteryStage = stage),
                document.CoreLotteryDrawRecords ?? []), cancellationToken)
            : yamlStage.MutateAsync(document => new StageState(Apply(document.Stage, stage => document.Stage = stage), null), cancellationToken);
    }

    private sealed record StageState(CoreLotteryStage? Stage, IReadOnlyList<CoreLotteryDrawRecord>? Records);
}
