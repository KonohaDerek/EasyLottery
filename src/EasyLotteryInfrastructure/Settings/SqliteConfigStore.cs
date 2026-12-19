using System.Text.Json;
using System.Runtime.CompilerServices;
using EasyLotteryInfrastructure.DonateActivities;
using EasyLotteryDomain.Models.Config;
using EasyLotteryDomain.Services;
using EasyLotteryInfrastructure.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace EasyLotteryInfrastructure.Settings;

public sealed class SqliteConfigStore(
    IOptions<StorageProviderOptions> options,
    SqliteDonateActivityRepository? donateRepository = null) : IEasyLotteryConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConditionalWeakTable<EasyLotteryConfigDocument, SettingsBaseline> _loadedDocuments = new();
    // SQLite serializes each transaction, but a restore spans several steps; this keeps every settings and attempt
    // write in the process out of the whole restore.
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private int _waitingWriters;

    /// <summary>Test seam awaited at each <see cref="SettingsRestoreSteps"/> step while writes are held off.</summary>
    internal Func<string, Task>? RestoreCheckpoint { get; set; }

    internal int WaitingWriters => Volatile.Read(ref _waitingWriters);

    public async Task<EasyLotteryConfigDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM config_documents WHERE id = 1";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        var document = value is string json
            ? JsonSerializer.Deserialize<EasyLotteryConfigDocument>(json, JsonOptions) ?? new EasyLotteryConfigDocument()
            : new EasyLotteryConfigDocument();
        _loadedDocuments.Add(document, new SettingsBaseline(SerializeDrawingRules(document)));
        return document;
    }

    public async Task SaveAsync(EasyLotteryConfigDocument document, CancellationToken cancellationToken = default)
    {
        using var gate = await EnterWriteGateAsync(cancellationToken);
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        _loadedDocuments.TryGetValue(document, out var baseline);
        var current = await ReadDocumentAsync(connection, transaction, cancellationToken);
        if (baseline is not null && baseline.DrawingRulesJson == SerializeDrawingRules(document))
        {
            // Legacy load-edit-save callers do not own DrawingRules. Preserve a
            // newer resource update instead of writing their stale full snapshot.
            document.DrawingRules = current.DrawingRules;
        }
        // Only ChatAnnouncementAttemptRepository changes attempts; a stale snapshot or a YAML import adds new keys at most.
        document.ChatAnnouncementAttempts = ChatAnnouncementAttemptHistory.Merge(current.ChatAnnouncementAttempts, document.ChatAnnouncementAttempts);
        await WriteDocumentAsync(connection, transaction, document, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (baseline is not null) baseline.DrawingRulesJson = SerializeDrawingRules(document);
        if (donateRepository is not null)
            await donateRepository.SaveSnapshotAsync(document.DonateLotteryActivities, cancellationToken);
    }

    public Task<TResult> MutateSettingsAsync<TResult>(Func<EasyLotteryConfigDocument, TResult> update, CancellationToken cancellationToken = default) =>
        MutateSettingsAsync(update, updateDonateSnapshot: false, cancellationToken);

    public async Task<TResult> MutateSettingsAsync<TResult>(
        Func<EasyLotteryConfigDocument, TResult> update,
        bool updateDonateSnapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);
        using var gate = await EnterWriteGateAsync(cancellationToken);
        await using var connection = await OpenAsync(cancellationToken);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var document = await ReadDocumentAsync(connection, transaction, cancellationToken);
        var result = update(document);
        await WriteDocumentAsync(connection, transaction, document, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        if (updateDonateSnapshot && donateRepository is not null)
            await donateRepository.SaveSnapshotAsync(document.DonateLotteryActivities, cancellationToken);
        return result;
    }

    /// <summary>
    /// Replaces the whole database with a staged copy of a backup. Attempts recorded since the backup are merged into
    /// the staged copy first, and the live database changes only in the final online-backup step, which SQLite applies
    /// as one transaction. A cancellation or failure before that step leaves the live database untouched.
    /// </summary>
    public async Task RestoreAsync(string stagedPath, Action beforeReplace, CancellationToken cancellationToken)
    {
        using var gate = await EnterWriteGateAsync(cancellationToken);
        List<ChatAnnouncementAttempt> currentAttempts;
        await using (var live = await OpenAsync(cancellationToken))
            currentAttempts = (await ReadDocumentAsync(live, null, cancellationToken)).ChatAnnouncementAttempts;
        await CheckpointAsync(SettingsRestoreSteps.AttemptsRead);

        await using var staged = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = stagedPath, Pooling = false }.ToString());
        await staged.OpenAsync(cancellationToken);
        await using (var transaction = staged.BeginTransaction(deferred: false))
        {
            var document = await ReadDocumentAsync(staged, transaction, cancellationToken);
            document.ChatAnnouncementAttempts = ChatAnnouncementAttemptHistory.Merge(currentAttempts, document.ChatAnnouncementAttempts);
            await WriteDocumentAsync(staged, transaction, document, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        await CheckpointAsync(SettingsRestoreSteps.Staged);
        cancellationToken.ThrowIfCancellationRequested();

        // From here on the restore completes even if the caller goes away.
        beforeReplace();
        await using var target = await OpenAsync(CancellationToken.None);
        await using (var busyTimeout = target.CreateCommand())
        {
            busyTimeout.CommandText = "PRAGMA busy_timeout = 30000";
            await busyTimeout.ExecuteNonQueryAsync(CancellationToken.None);
        }
        staged.BackupDatabase(target);
        await CheckpointAsync(SettingsRestoreSteps.Replaced);
    }

    private async Task<IDisposable> EnterWriteGateAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _waitingWriters);
        try
        {
            await _writeGate.WaitAsync(cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _waitingWriters);
        }
        return new GateRelease(_writeGate);
    }

    private Task CheckpointAsync(string step) => RestoreCheckpoint?.Invoke(step) ?? Task.CompletedTask;

    private sealed class GateRelease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private static async Task<EasyLotteryConfigDocument> ReadDocumentAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT payload_json FROM config_documents WHERE id = 1";
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is string json
            ? JsonSerializer.Deserialize<EasyLotteryConfigDocument>(json, JsonOptions) ?? new EasyLotteryConfigDocument()
            : new EasyLotteryConfigDocument();
    }

    private static async Task WriteDocumentAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EasyLotteryConfigDocument document,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "INSERT INTO config_documents (id, payload_json, updated_at_utc) VALUES (1, $payload, $updated) ON CONFLICT(id) DO UPDATE SET payload_json = excluded.payload_json, updated_at_utc = excluded.updated_at_utc";
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(document, JsonOptions));
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static string SerializeDrawingRules(EasyLotteryConfigDocument document) =>
        JsonSerializer.Serialize(document.DrawingRules, JsonOptions);

    private sealed class SettingsBaseline(string drawingRulesJson)
    {
        public string DrawingRulesJson { get; set; } = drawingRulesJson;
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(options.Value.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }
}
