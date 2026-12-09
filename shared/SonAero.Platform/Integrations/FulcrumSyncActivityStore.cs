using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;

namespace SonAero.Platform.Integrations;

// One row per known module. This is status, not a second scheduler or a job lock.
internal sealed class FulcrumSyncActivityStore(IServiceScopeFactory scopes,
    FulcrumSnapshotConnectionFactory connections)
{
    private readonly SemaphoreSlim schemaGate = new(1, 1);
    private bool initialized;

    public Task StartAsync(string module, string run, string trigger, long now, CancellationToken ct) =>
        UseAsync(async connection =>
        {
            await EnsureSchemaAsync(connection, ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            await using (var insert = Command(connection, IsSqlite(connection)
                ? "INSERT OR IGNORE INTO FulcrumSyncActivities (Module, RunId, [Trigger], State, StartedTicks, UpdatedTicks, CompletedTicks, LastSuccessfulTicks, Message) VALUES (@module, '', '', '', 0, 0, 0, 0, '')"
                : "INSERT INTO FulcrumSyncActivities (Module, RunId, [Trigger], State, StartedTicks, UpdatedTicks, CompletedTicks, LastSuccessfulTicks, Message) "
                  + "SELECT @module, '', '', '', 0, 0, 0, 0, '' WHERE NOT EXISTS (SELECT 1 FROM FulcrumSyncActivities WITH (UPDLOCK, HOLDLOCK) WHERE Module = @module)",
                ("@module", module)))
            {
                insert.Transaction = transaction;
                await insert.ExecuteNonQueryAsync(ct);
            }
            await using var update = Command(connection,
                "UPDATE FulcrumSyncActivities SET RunId = @run, [Trigger] = @trigger, State = 'running', "
                + "StartedTicks = @now, UpdatedTicks = @now, CompletedTicks = 0, Message = 'Pulling Fulcrum data.' WHERE Module = @module",
                ("@module", module), ("@run", run), ("@trigger", trigger), ("@now", now));
            update.Transaction = transaction;
            await update.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }, ct);

    public Task<bool> HeartbeatAsync(string module, string run, long now, CancellationToken ct) =>
        UseAsync(async connection =>
        {
            await using var command = Command(connection,
                "UPDATE FulcrumSyncActivities SET UpdatedTicks = @now WHERE Module = @module AND RunId = @run AND State = 'running'",
                ("@module", module), ("@run", run), ("@now", now));
            return await command.ExecuteNonQueryAsync(ct) == 1;
        }, ct);

    public Task FinishAsync(string module, string run, string state, string message, long now, CancellationToken ct) =>
        UseAsync(async connection =>
        {
            await using var command = Command(connection,
                "UPDATE FulcrumSyncActivities SET State = @state, Message = @message, UpdatedTicks = @now, CompletedTicks = @now, "
                + "LastSuccessfulTicks = CASE WHEN @state = 'completed' THEN @now ELSE LastSuccessfulTicks END "
                + "WHERE Module = @module AND RunId = @run AND State = 'running'",
                ("@module", module), ("@run", run), ("@state", state), ("@message", message), ("@now", now));
            return await command.ExecuteNonQueryAsync(ct);
        }, ct);

    // Status polling must not bootstrap schema, renew a heartbeat, or launch work.
    public Task<IReadOnlyList<FulcrumSyncActivity>> ReadAsync(CancellationToken ct) =>
        UseAsync<IReadOnlyList<FulcrumSyncActivity>>(async connection =>
        {
            await using (var exists = Command(connection, IsSqlite(connection)
                ? "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'FulcrumSyncActivities'"
                : "SELECT COUNT(*) FROM sys.tables WHERE object_id = OBJECT_ID(N'FulcrumSyncActivities', N'U')"))
                if (Convert.ToInt32(await exists.ExecuteScalarAsync(ct)) == 0) return [];
            await using var command = Command(connection,
                "SELECT Module, RunId, [Trigger], State, StartedTicks, UpdatedTicks, CompletedTicks, LastSuccessfulTicks, Message FROM FulcrumSyncActivities ORDER BY Module");
            await using var reader = await command.ExecuteReaderAsync(ct);
            var result = new List<FulcrumSyncActivity>();
            while (await reader.ReadAsync(ct))
                result.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    Time(reader.GetInt64(4)), Time(reader.GetInt64(5)), OptionalTime(reader.GetInt64(6)),
                    OptionalTime(reader.GetInt64(7)), reader.GetString(8)));
            return result;
        }, ct);

    private async Task<T> UseAsync<T>(Func<DbConnection, Task<T>> action, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        await using var connection = connections(scope.ServiceProvider);
        if (connection.State != System.Data.ConnectionState.Open) await connection.OpenAsync(ct);
        return await action(connection);
    }

    private async Task EnsureSchemaAsync(DbConnection connection, CancellationToken ct)
    {
        if (Volatile.Read(ref initialized)) return;
        await schemaGate.WaitAsync(ct);
        try
        {
            if (initialized) return;
            await using var command = Command(connection, IsSqlite(connection) ? SqliteSchema : SqlServerSchema);
            await command.ExecuteNonQueryAsync(ct);
            Volatile.Write(ref initialized, true);
        }
        finally { schemaGate.Release(); }
    }

    private static DbCommand Command(DbConnection connection, string text, params (string Name, object Value)[] values)
    {
        var command = connection.CreateCommand();
        command.CommandText = text;
        command.CommandTimeout = 30;
        foreach (var (name, value) in values)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        return command;
    }

    private static bool IsSqlite(DbConnection connection) => connection.GetType().Name == "SqliteConnection";
    private static DateTimeOffset Time(long ticks) => new(ticks, TimeSpan.Zero);
    private static DateTimeOffset? OptionalTime(long ticks) => ticks == 0 ? null : Time(ticks);

    private const string SqliteSchema = """
        CREATE TABLE IF NOT EXISTS FulcrumSyncActivities (
            Module TEXT NOT NULL PRIMARY KEY, RunId TEXT NOT NULL, [Trigger] TEXT NOT NULL, State TEXT NOT NULL,
            StartedTicks INTEGER NOT NULL, UpdatedTicks INTEGER NOT NULL, CompletedTicks INTEGER NOT NULL,
            LastSuccessfulTicks INTEGER NOT NULL, Message TEXT NOT NULL
        );
        """;

    private const string SqlServerSchema = """
        DECLARE @lockResult int;
        EXEC @lockResult = sys.sp_getapplock @Resource = N'Arda.FulcrumSyncActivities.Schema',
            @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 30000;
        IF @lockResult < 0 THROW 51000, 'Could not initialize Fulcrum activity status.', 1;
        BEGIN TRY
            IF OBJECT_ID(N'FulcrumSyncActivities', N'U') IS NULL
                CREATE TABLE FulcrumSyncActivities (
                    Module nvarchar(80) NOT NULL CONSTRAINT PK_FulcrumSyncActivities PRIMARY KEY,
                    RunId varchar(32) NOT NULL, [Trigger] nvarchar(16) NOT NULL, State nvarchar(24) NOT NULL,
                    StartedTicks bigint NOT NULL, UpdatedTicks bigint NOT NULL, CompletedTicks bigint NOT NULL,
                    LastSuccessfulTicks bigint NOT NULL, Message nvarchar(200) NOT NULL
                );
            EXEC sys.sp_releaseapplock @Resource = N'Arda.FulcrumSyncActivities.Schema', @LockOwner = 'Session';
        END TRY
        BEGIN CATCH
            EXEC sys.sp_releaseapplock @Resource = N'Arda.FulcrumSyncActivities.Schema', @LockOwner = 'Session';
            THROW;
        END CATCH;
        """;
}
