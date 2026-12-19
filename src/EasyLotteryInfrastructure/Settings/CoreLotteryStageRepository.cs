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
            ? await MutateAndProjectAsync((_, _) => false, cancellationToken)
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

    public Task<CoreLotteryStageSnapshot> UpdateDisplayAsync(
        int participantCount, int entryCount, string currentPrize, CancellationToken cancellationToken = default) =>
        MutateAndProjectAsync((stage, now) => stage.UpdateDisplay(participantCount, entryCount, currentPrize, now), cancellationToken);

    public Task<CoreLotteryStageSnapshot> StartCountdownAsync(int seconds, CancellationToken cancellationToken = default) =>
        MutateAndProjectAsync((stage, now) => stage.StartCountdown(seconds, now), cancellationToken);

    public Task<CoreLotteryStageSnapshot> CancelCountdownAsync(CancellationToken cancellationToken = default) =>
        MutateAndProjectAsync((stage, now) => stage.CancelCountdown(now), cancellationToken);

    public Task<CoreLotteryStageSnapshot> StartNewRoundAsync(CancellationToken cancellationToken = default) =>
        MutateAndProjectAsync((stage, now) => stage.StartNewRound(now), cancellationToken);

    /// <param name="onRotated">
    /// Runs with the previous StageId as soon as the rotation is stored, before the new stage is projected, so the
    /// old overlays are told even when projecting fails or is cancelled.
    /// </param>
    public async Task<CoreLotteryStageSnapshot> RotateAsync(Func<Guid, Task> onRotated, CancellationToken cancellationToken = default)
    {
        var previousStageId = Guid.Empty;
        var state = await MutateAsync((stage, now) =>
        {
            previousStageId = stage.StageId;
            return stage.Rotate(now);
        }, createIfMissing: true, cancellationToken);
        await onRotated(previousStageId);
        return await ProjectAsync(state.Stage!, state.Records, cancellationToken);
    }

    /// <summary>
    /// Called after a draw record is newly saved. Null, and nothing written, when no overlay stage was ever created or
    /// the draw belongs to a round that ended before this update.
    /// </summary>
    public Task<CoreLotteryStageSnapshot?> RecordRevealAsync(DateTimeOffset drawnAtUtc, CancellationToken cancellationToken = default) =>
        MutateExistingAsync((stage, now) => stage.RecordReveal(drawnAtUtc, now), cancellationToken);

    /// <summary>Called after draw records were replaced wholesale; null when no overlay stage was ever created.</summary>
    public Task<CoreLotteryStageSnapshot?> RefreshAsync(CancellationToken cancellationToken = default) =>
        MutateExistingAsync((stage, now) => stage.Refresh(now), cancellationToken);

    private async Task<CoreLotteryStageSnapshot?> MutateExistingAsync(Func<CoreLotteryStage, DateTimeOffset, bool> change, CancellationToken cancellationToken)
    {
        var state = await MutateAsync(change, createIfMissing: false, cancellationToken);
        return state.Changed ? await ProjectAsync(state.Stage!, state.Records, cancellationToken) : null;
    }

    private async Task<CoreLotteryStageSnapshot> MutateAndProjectAsync(Func<CoreLotteryStage, DateTimeOffset, bool> change, CancellationToken cancellationToken)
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

    /// <param name="change">Returns false when it left the stage as it was; with no stage created, nothing is written.</param>
    private Task<StageState> MutateAsync(Func<CoreLotteryStage, DateTimeOffset, bool> change, bool createIfMissing, CancellationToken cancellationToken)
    {
        (CoreLotteryStage? Stage, bool Changed) Apply(CoreLotteryStage? current, Action<CoreLotteryStage> store)
        {
            var now = timeProvider.GetUtcNow();
            if (current is not null) return (current, change(current, now));
            if (!createIfMissing) return (null, false);
            current = CoreLotteryStage.Create(now);
            store(current);
            change(current, now);
            return (current, true);
        }

        return UsesSqlite
            ? sqliteStore.MutateSettingsIfChangedAsync(document =>
            {
                var (stage, changed) = Apply(document.CoreLotteryStage, stage => document.CoreLotteryStage = stage);
                return (new StageState(stage, document.CoreLotteryDrawRecords ?? [], changed), changed);
            }, cancellationToken)
            : yamlStage.MutateIfChangedAsync(document =>
            {
                var (stage, changed) = Apply(document.Stage, stage => document.Stage = stage);
                return (new StageState(stage, null, changed), changed);
            }, cancellationToken);
    }

    private sealed record StageState(CoreLotteryStage? Stage, IReadOnlyList<CoreLotteryDrawRecord>? Records, bool Changed = false);
}
