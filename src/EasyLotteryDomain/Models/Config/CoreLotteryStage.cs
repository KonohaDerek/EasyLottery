namespace EasyLotteryDomain.Models.Config;

/// <summary>
/// Server-persisted display state that read-only OBS overlays follow. Revealed results are not copied here; they are
/// derived from core draw records saved at or after <see cref="RoundStartedAtUtc"/>.
/// </summary>
public sealed class CoreLotteryStage
{
    public const int MaxCount = 1_000_000;
    public const int MaxPrizeLength = 120;
    public const int MaxCountdownSeconds = 60;

    /// <summary>OBS token resource id; rotating it makes every previously shared overlay link unreadable.</summary>
    public Guid StageId { get; set; }
    /// <summary>Monotonic across restarts; overlays drop snapshots older than the one they hold.</summary>
    public long Revision { get; set; }
    public DateTimeOffset RoundStartedAtUtc { get; set; }
    public int ParticipantCount { get; set; }
    public int EntryCount { get; set; }
    public string CurrentPrize { get; set; } = "";
    public DateTimeOffset? CountdownEndsAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }

    public static CoreLotteryStage Create(DateTimeOffset now) => new()
    {
        StageId = Guid.NewGuid(),
        Revision = 1,
        RoundStartedAtUtc = now,
        UpdatedAtUtc = now
    };

    /// <returns>False when nothing changed, so repeated syncs from the management page do not bump the revision.</returns>
    public bool UpdateDisplay(int participantCount, int entryCount, string currentPrize, DateTimeOffset now)
    {
        if (ParticipantCount == participantCount && EntryCount == entryCount && CurrentPrize == currentPrize) return false;
        ParticipantCount = participantCount;
        EntryCount = entryCount;
        CurrentPrize = currentPrize;
        Touch(now);
        return true;
    }

    public bool StartCountdown(int seconds, DateTimeOffset now)
    {
        CountdownEndsAtUtc = now.AddSeconds(seconds);
        return Touch(now);
    }

    public bool CancelCountdown(DateTimeOffset now)
    {
        if (CountdownEndsAtUtc is null) return false;
        CountdownEndsAtUtc = null;
        Touch(now);
        return true;
    }

    /// <summary>A newly saved draw ends any countdown; the result itself comes from the draw record.</summary>
    /// <returns>
    /// False for a draw from an earlier round: a new round or rotation committed between saving the draw and this
    /// update, and the draw is not part of what overlays now show.
    /// </returns>
    public bool RecordReveal(DateTimeOffset drawnAtUtc, DateTimeOffset now)
    {
        if (drawnAtUtc < RoundStartedAtUtc) return false;
        CountdownEndsAtUtc = null;
        return Touch(now);
    }

    /// <summary>Draw records were replaced outside the stage (import, restore), so overlays must re-read them.</summary>
    public bool Refresh(DateTimeOffset now) => Touch(now);

    public bool StartNewRound(DateTimeOffset now)
    {
        RoundStartedAtUtc = now;
        CountdownEndsAtUtc = null;
        return Touch(now);
    }

    public bool Rotate(DateTimeOffset now)
    {
        StageId = Guid.NewGuid();
        return StartNewRound(now);
    }

    private bool Touch(DateTimeOffset now)
    {
        Revision++;
        UpdatedAtUtc = now;
        return true;
    }
}

/// <summary>Own YAML file so frequent stage writes do not rotate the draw-history backups out.</summary>
public sealed class CoreLotteryStageYamlDocument : IYamlVersionedDocument
{
    public int ConfigVersion { get; set; } = YamlDocumentSchema.CurrentVersion;
    public CoreLotteryStage? Stage { get; set; }
}
