using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ChatApp.Core.Lightweight;
using ChatApp.Core.Security;
using ChatApp.Core.Settings;
using Microsoft.Data.Sqlite;

namespace ChatApp.Infrastructure.Lightweight;

public sealed partial class ConversationStore
{
    private const int MaxTitleLength = 100;
    private const int UniqueConstraint = 2067; // SQLITE_CONSTRAINT_UNIQUE
    private readonly string connectionString;

    public static string DefaultPath
    {
        get
        {
            var directory = Environment.GetEnvironmentVariable("CHATAPP_LITE_DATA_DIR");
            if (string.IsNullOrWhiteSpace(directory))
                directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ChatAppLite");
            return Path.Combine(directory, "chatapp-lite.db");
        }
    }

    public ConversationStore(string path)
    {
        var absolutePath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(absolutePath)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = absolutePath,
            ForeignKeys = true,
            Pooling = false
        }.ToString();

        using var db = Open();
        BackupBeforeUpgrade(db, absolutePath);
        using var transaction = db.BeginTransaction();
        using var schema = Command(db, """
            CREATE TABLE IF NOT EXISTS Conversations (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Title TEXT NOT NULL,
                IsHidden INTEGER NOT NULL DEFAULT 0,
                UpdatedAt INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS Messages (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ConversationId INTEGER NOT NULL REFERENCES Conversations(Id),
                IsAssistant INTEGER NOT NULL,
                Content TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS Messages_Conversation ON Messages(ConversationId, Id);
            CREATE TABLE IF NOT EXISTS ConversationSummaries (
                ConversationId INTEGER PRIMARY KEY REFERENCES Conversations(Id),
                SummaryText TEXT NOT NULL,
                ThroughMessageId INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS MemoryCursors (
                ConversationId INTEGER PRIMARY KEY REFERENCES Conversations(Id),
                ThroughMessageId INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS MemoryEntries (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ConversationId INTEGER NOT NULL REFERENCES Conversations(Id),
                Content TEXT NOT NULL,
                Keywords TEXT NOT NULL,
                UNIQUE(ConversationId, Content)
            );
            CREATE TABLE IF NOT EXISTS MemoryReferences (
                TargetConversationId INTEGER NOT NULL REFERENCES Conversations(Id) ON DELETE CASCADE,
                SourceMemoryEntryId INTEGER NOT NULL REFERENCES MemoryEntries(Id) ON DELETE CASCADE,
                PRIMARY KEY(TargetConversationId, SourceMemoryEntryId)
            );
            CREATE TABLE IF NOT EXISTS KeyProfiles (
                KeyHash TEXT PRIMARY KEY,
                Endpoint TEXT NOT NULL,
                Model TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS ChatSettings (
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                Endpoint TEXT NOT NULL,
                Model TEXT NOT NULL,
                ApiKey TEXT NOT NULL
            );
            """, transaction);
        schema.ExecuteNonQuery();
        EnsureUniqueTitles(db, transaction);
        Upgrade(db, transaction);
        transaction.Commit();
    }

    private static void EnsureUniqueTitles(SqliteConnection db, SqliteTransaction transaction)
    {
        using var index = Command(db, "CREATE UNIQUE INDEX IF NOT EXISTS Conversations_Title ON Conversations (Title)", transaction);
        try
        {
            index.ExecuteNonQuery();
            return;
        }
        catch (SqliteException error) when (error.SqliteExtendedErrorCode == UniqueConstraint)
        {
            // Keep the earliest conversation's title and disambiguate legacy duplicates.
        }

        var duplicates = new List<Conversation>();
        using (var query = Command(db, """
            SELECT Id, Title FROM Conversations AS current
            WHERE EXISTS (
                SELECT 1 FROM Conversations AS earlier
                WHERE earlier.Title = current.Title AND earlier.Id < current.Id
            )
            ORDER BY Id
            """, transaction))
        using (var reader = query.ExecuteReader())
        {
            while (reader.Read())
                duplicates.Add(new(reader.GetInt32(0), reader.GetString(1)));
        }

        using var update = Command(db, "UPDATE Conversations SET Title = $title WHERE Id = $id", transaction,
            ("$title", ""), ("$id", 0));
        foreach (var duplicate in duplicates)
        {
            update.Parameters["$title"].Value = AvailableTitle(db, transaction, duplicate.Title);
            update.Parameters["$id"].Value = duplicate.Id;
            update.ExecuteNonQuery();
        }
        index.ExecuteNonQuery();
    }

    public ChatConnection? LoadSettings()
    {
        using var db = Open();
        using var command = Command(db, "SELECT Endpoint, Model, ApiKey FROM ChatSettings WHERE Id = 1");
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        var settings = new ChatConnection(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        SecretRedaction.Register(settings.ApiKey);
        return settings;
    }

    public (string Endpoint, string Model)? FindKeyProfile(string key)
    {
        using var db = Open();
        using var query = Command(db, """
            SELECT Endpoint, Model FROM ChatSettings WHERE Id = 1 AND ApiKey = $key
            UNION ALL SELECT Endpoint, Model FROM KeyProfiles WHERE KeyHash = $hash LIMIT 1
            """, null, ("$key", key), ("$hash", Fingerprint(key)));
        using var reader = query.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetString(1)) : null;
    }

    private static string Fingerprint(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static void RememberProfile(SqliteConnection db, SqliteTransaction tx, string key, string endpoint, string model)
    {
        using var cmd = Command(db, """
            INSERT INTO KeyProfiles(KeyHash, Endpoint, Model) VALUES ($hash, $endpoint, $model)
            ON CONFLICT(KeyHash) DO UPDATE SET Endpoint = excluded.Endpoint, Model = excluded.Model
            """, tx, ("$hash", Fingerprint(key)), ("$endpoint", endpoint), ("$model", model));
        cmd.ExecuteNonQuery();
    }

    public void SaveSettings(ChatConnection settings)
    {
        SecretRedaction.Register(settings.ApiKey);
        var endpoint = RemoteApiEndpointPolicy.NormalizeOrThrow(settings.Endpoint).ToString().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(settings.Model) || string.IsNullOrWhiteSpace(settings.ApiKey))
            throw new InvalidOperationException("请填写聊天模型和 API Key。");
        using var db = Open();
        using var tx = db.BeginTransaction();
        // Remember the active profile as well when upgrading a pre-profile database.
        using (var old = Command(db, "SELECT ApiKey, Endpoint, Model FROM ChatSettings WHERE Id = 1", tx))
        using (var reader = old.ExecuteReader())
        {
            if (reader.Read())
                RememberProfile(db, tx, reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }
        RememberProfile(db, tx, settings.ApiKey.Trim(), endpoint, settings.Model.Trim());
        using var command = Command(db, """
            INSERT INTO ChatSettings (Id, Endpoint, Model, ApiKey) VALUES (1, $endpoint, $model, $key)
            ON CONFLICT(Id) DO UPDATE SET Endpoint = excluded.Endpoint, Model = excluded.Model, ApiKey = excluded.ApiKey
            """, tx, ("$endpoint", endpoint), ("$model", settings.Model.Trim()), ("$key", settings.ApiKey.Trim()));
        command.ExecuteNonQuery();
        tx.Commit();
    }

    public IReadOnlyList<Conversation> ListConversations(bool archived = false)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT Id, Title, Mode, Revision, CreatedAt, TitleState, ForgottenThrough
            FROM Conversations WHERE IsHidden = $hidden ORDER BY UpdatedAt DESC, Id DESC
            """, null, ("$hidden", archived));
        using var reader = command.ExecuteReader();
        var items = new List<Conversation>();
        while (reader.Read())
            items.Add(ReadConversation(reader));
        return items;
    }

    public Conversation? GetConversation(int id)
    {
        using var db = Open();
        using var command = Command(db, "SELECT Id, Title, Mode, Revision, CreatedAt, TitleState, ForgottenThrough FROM Conversations WHERE Id = $id AND IsHidden = 0", null, ("$id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadConversation(reader) : null;
    }

    private static Conversation ReadConversation(SqliteDataReader reader) =>
        new(reader.GetInt32(0), reader.GetString(1), (ConversationMode)reader.GetInt32(2), reader.GetInt32(3),
            reader.IsDBNull(4) ? null : DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
            (ConversationTitleState)reader.GetInt32(5), reader.GetInt32(6));

    public Conversation CreateConversation(ConversationMode mode = ConversationMode.Author)
    {
        var now = DateTimeOffset.Now;
        var timestamp = now.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: false);
        var title = AvailableTitle(db, transaction, timestamp);
        var id = InsertConversation(db, transaction, title, mode, now, ConversationTitleState.Pending);
        transaction.Commit();
        return new(id, title, mode, CreatedAt: DateTimeOffset.FromUnixTimeMilliseconds(now.ToUnixTimeMilliseconds()),
            TitleState: ConversationTitleState.Pending);
    }

    public int CreateConversation(string title, ConversationMode mode = ConversationMode.Author)
    {
        using var db = Open();
        return InsertConversation(db, null, NormalizeTitle(title), mode, DateTimeOffset.UtcNow, ConversationTitleState.Manual);
    }

    private static int InsertConversation(SqliteConnection db, SqliteTransaction? transaction, string title, ConversationMode mode,
        DateTimeOffset now, ConversationTitleState titleState)
    {
        using var command = Command(db, """
            INSERT INTO Conversations (Title, UpdatedAt, Mode, CreatedAt, TitleState)
            VALUES ($title, $now, $mode, $now, $state) RETURNING Id
            """, transaction, ("$title", title), ("$now", now.ToUnixTimeMilliseconds()), ("$mode", (int)mode),
            ("$state", (int)titleState));
        try
        {
            return Convert.ToInt32(command.ExecuteScalar());
        }
        catch (SqliteException error) when (error.SqliteExtendedErrorCode == UniqueConstraint)
        {
            throw new InvalidOperationException("会话名称已存在，请换一个名称。", error);
        }
    }

    private static string AvailableTitle(SqliteConnection db, SqliteTransaction transaction, string title)
    {
        using var query = Command(db, "SELECT 1 FROM Conversations WHERE Title = $title LIMIT 1", transaction, ("$title", title));
        var candidate = title;
        for (var number = 2; query.ExecuteScalar() is not null; number++)
        {
            var suffix = "-" + number.ToString(CultureInfo.InvariantCulture);
            candidate = title[..Math.Min(title.Length, MaxTitleLength - suffix.Length)] + suffix;
            query.Parameters["$title"].Value = candidate;
        }
        return candidate;
    }

    public void Rename(int id, string title)
    {
        using var db = Open();
        using var command = Command(db, "UPDATE Conversations SET Title = $title, TitleState = $state WHERE Id = $id AND IsHidden = 0",
            null, ("$title", NormalizeTitle(title)), ("$id", id), ("$state", (int)ConversationTitleState.Manual));
        try
        {
            command.ExecuteNonQuery();
        }
        catch (SqliteException error) when (error.SqliteExtendedErrorCode == UniqueConstraint)
        {
            throw new InvalidOperationException("会话名称已存在，请换一个名称。", error);
        }
    }

    public void Hide(int id)
    {
        using var db = Open();
        using var command = Command(db, "UPDATE Conversations SET IsHidden = 1 WHERE Id = $id",
            null, ("$id", id));
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<StoredMessage> ReadMessages(int id, int afterId = 0, int throughId = int.MaxValue, int limit = int.MaxValue, bool includeArchive = false)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT Id, IsAssistant, Content, Director, Sources, Continuation, Pending, GenerationInput, Archived, SelectedVersion FROM Messages
            WHERE ConversationId = $id AND (IsEffective = 1 OR ($archive AND Archived = 1)) AND Id > $after AND Id <= $through ORDER BY Id LIMIT $limit
            """, null, ("$id", id), ("$after", afterId), ("$archive", includeArchive), ("$through", throughId), ("$limit", limit));
        using var reader = command.ExecuteReader();
        var items = new List<StoredMessage>();
        while (reader.Read())
            items.Add(new(reader.GetInt32(0), reader.GetBoolean(1), reader.GetString(2), reader.GetBoolean(3), reader.GetString(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetBoolean(8), reader.GetInt32(9)));
        return items;
    }

    public IReadOnlyList<string> ReadAgreementChangeStatements(int id, int after, int through)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT Content FROM Messages
            WHERE ConversationId = $id AND IsEffective = 1 AND IsAssistant = 0
              AND Director = 0 AND Pending = 0 AND Sources = '[]'
              AND Id > $after AND Id <= $through AND length(Content) <= 300
              AND (instr(Content, '改到') > 0 OR instr(Content, '改为') > 0
                OR instr(Content, '改成') > 0 OR instr(Content, '改在') > 0
                OR instr(Content, '作废') > 0 OR instr(Content, '已定在') > 0
                OR instr(Content, '已改至') > 0)
            ORDER BY Id DESC LIMIT 8
            """, null, ("$id", id), ("$after", after), ("$through", through));
        using var reader = command.ExecuteReader();
        var statements = new List<string>();
        while (reader.Read())
            statements.Add(reader.GetString(0));
        statements.Reverse();
        return statements;
    }

    public IReadOnlyList<string> ReadConfidentialityInstructions(int id, int after, int through)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT Content FROM Messages
            WHERE ConversationId = $id AND IsEffective = 1 AND IsAssistant = 0
              AND Id > $after AND Id <= $through AND instr(Content, '告诉') > 0
            ORDER BY Id
            """, null, ("$id", id), ("$after", after), ("$through", through));
        using var reader = command.ExecuteReader();
        var inputs = new List<string>();
        while (reader.Read())
            inputs.Add(reader.GetString(0));
        return inputs;
    }

    public IReadOnlyList<StoredMessage> ReadRecentMessages(int id, int limit, int throughId = int.MaxValue)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT Id, IsAssistant, Content, Director, Sources, Continuation, Pending, GenerationInput, Archived, SelectedVersion FROM Messages
            WHERE ConversationId = $id AND IsEffective = 1 AND Id <= $through ORDER BY Id DESC LIMIT $limit
            """, null, ("$id", id), ("$limit", limit), ("$through", throughId));
        using var reader = command.ExecuteReader();
        var items = new List<StoredMessage>();
        while (reader.Read())
            items.Add(new(reader.GetInt32(0), reader.GetBoolean(1), reader.GetString(2), reader.GetBoolean(3), reader.GetString(4), reader.GetBoolean(5), reader.GetBoolean(6), reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetBoolean(8), reader.GetInt32(9)));
        items.Reverse();
        return items;
    }

    public int AppendTurn(int id, int expectedLastMessage, string input, string reply) =>
        CommitTurn(id, expectedLastMessage, null, input, reply, false, [], []);

    public ConversationSummary? ReadSummary(int id)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT ThroughMessageId, SummaryText FROM ConversationSummaries WHERE ConversationId = $id
            """, null, ("$id", id));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetInt32(0), reader.GetString(1)) : null;
    }

    public bool SaveSummary(int id, int expected, int throughId, string text, int? revision = null,
        IReadOnlyList<StoredMessage>? batch = null, int forgottenThrough = 0)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        if (batch is not null && !MatchesConfirmedMessages(db, transaction, id, batch))
            return false;
        using var command = Command(db, """
            INSERT INTO ConversationSummaries (ConversationId, ThroughMessageId, SummaryText)
            SELECT $id, $through, $text
            WHERE $through > $expected
              AND EXISTS (SELECT 1 FROM Conversations WHERE Id = $id AND IsHidden = 0
                   AND ForgottenThrough = $forgotten AND ForgottenThrough < $through)
              AND $expected = COALESCE((SELECT ThroughMessageId FROM ConversationSummaries WHERE ConversationId = $id), 0)
              AND EXISTS (SELECT 1 FROM Messages WHERE Id = $through AND ConversationId = $id AND IsAssistant = 1 AND IsEffective = 1 AND Pending = 0)
              AND ($revision IS NULL OR $revision = (SELECT Revision FROM Conversations WHERE Id = $id))
            ON CONFLICT(ConversationId) DO UPDATE
            SET ThroughMessageId = excluded.ThroughMessageId, SummaryText = excluded.SummaryText
            """, transaction, ("$id", id), ("$through", throughId), ("$text", text), ("$expected", expected), ("$forgotten", forgottenThrough), ("$revision", (object?)revision ?? DBNull.Value));
        if (command.ExecuteNonQuery() != 1)
            return false;
        transaction.Commit();
        return true;
    }

    public int ReadMemoryCursor(int id)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT MAX(ForgottenThrough, COALESCE((SELECT ThroughMessageId FROM MemoryCursors WHERE ConversationId = $id), 0))
            FROM Conversations WHERE Id = $id
            """, null, ("$id", id));
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public bool SaveMemories(int id, int expected, int throughId, IReadOnlyList<MemoryFact> facts, int? revision = null, IReadOnlyList<StoredMessage>? batch = null)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        if (batch is not null && !MatchesConfirmedMessages(db, transaction, id, batch))
            return false;
        using var cursor = Command(db, """
            INSERT INTO MemoryCursors (ConversationId, ThroughMessageId)
            SELECT $id, $through
            WHERE $through > $expected
              AND EXISTS (SELECT 1 FROM Conversations WHERE Id = $id AND IsHidden = 0 AND ForgottenThrough < $through
                AND $expected = MAX(ForgottenThrough,
                    COALESCE((SELECT ThroughMessageId FROM MemoryCursors WHERE ConversationId = $id), 0)))
              AND EXISTS (SELECT 1 FROM Messages WHERE Id = $through AND ConversationId = $id AND IsAssistant = 1 AND IsEffective = 1 AND Pending = 0)
              AND ($revision IS NULL OR $revision = (SELECT Revision FROM Conversations WHERE Id = $id))
            ON CONFLICT(ConversationId) DO UPDATE SET ThroughMessageId = excluded.ThroughMessageId
            """, transaction, ("$id", id), ("$through", throughId), ("$expected", expected), ("$revision", (object?)revision ?? DBNull.Value));
        if (cursor.ExecuteNonQuery() != 1)
            return false;
        foreach (var fact in facts)
        {
            using var insert = Command(db, """
                INSERT INTO MemoryEntries (ConversationId, Content, Keywords, ThroughMessageId, Subject, Attribute, Evidence, EvidenceVersion)
                SELECT $id, $content, $keywords, $through, $subject, $attribute, $evidence,
                    (SELECT SelectedVersion FROM Messages WHERE Id = $evidence AND ConversationId = $id
                        AND Id <= $through AND IsEffective = 1 AND Pending = 0)
                WHERE ($subject <> '' OR NOT EXISTS (
                    SELECT 1 FROM CurrentMemories WHERE ConversationId = $id AND Content = $content AND Subject = ''
                )) AND ($attribute <> 'state:agreement-original' OR NOT EXISTS (
                    SELECT 1 FROM CurrentMemories
                    WHERE ConversationId = $id AND Subject = $subject AND Attribute = $attribute
                )) AND NOT EXISTS (
                    SELECT 1 FROM CurrentMemories prior
                    WHERE prior.ConversationId = $id AND prior.Subject = $subject AND prior.Attribute = $attribute
                      AND (prior.Manual = 1 OR prior.Locked = 1)
                      AND NOT EXISTS (
                          SELECT 1 FROM Messages evidence WHERE evidence.Id = $evidence AND evidence.ConversationId = $id
                            AND evidence.IsAssistant = 0 AND evidence.IsEffective = 1 AND evidence.Director = 0
                            AND evidence.Id > $expected AND evidence.Id <= $through
                            AND instr(evidence.Content, $content) > 0)
                )
                """, transaction, ("$id", id), ("$content", fact.Text), ("$keywords", JsonSerializer.Serialize(fact.Keywords)),
                ("$through", throughId), ("$subject", fact.Subject), ("$attribute", fact.Attribute), ("$evidence", fact.Evidence), ("$expected", expected));
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
        return true;
    }

    private static bool MatchesConfirmedMessages(SqliteConnection db, SqliteTransaction transaction, int id,
        IReadOnlyList<StoredMessage> batch)
    {
        using var verify = Command(db, """
            SELECT COUNT(*) FROM Messages m JOIN json_each($rows) b ON json_extract(b.value, '$.Id') = m.Id
                AND json_extract(b.value, '$.Content') = m.Content
                AND json_extract(b.value, '$.Sources') = m.Sources
                AND json_extract(b.value, '$.SelectedVersion') = m.SelectedVersion
            WHERE m.ConversationId = $id AND m.IsEffective = 1 AND m.Pending = 0
              AND m.Id > (SELECT ForgottenThrough FROM Conversations WHERE Id = $id)
            """, transaction, ("$id", id), ("$rows", JsonSerializer.Serialize(batch.Select(message => new { message.Id, message.Content, message.Sources, message.SelectedVersion }))));
        return Convert.ToInt32(verify.ExecuteScalar()) == batch.Count;
    }

    public IReadOnlyList<MemoryChoice> ListMemoryChoices(int target)
    {
        using var db = Open();
        using var command = Command(db, """
            SELECT m.Id, c.Id, c.Title, m.Content, r.SourceMemoryEntryId IS NOT NULL
            FROM CurrentMemories AS m
            JOIN Conversations AS c ON c.Id = m.ConversationId
            LEFT JOIN MemoryReferences AS r ON r.SourceMemoryEntryId = m.Id AND r.TargetConversationId = $target
            WHERE m.ConversationId <> $target AND m.Attribute NOT LIKE 'state:%'
            ORDER BY c.UpdatedAt DESC, c.Id DESC, m.Id DESC
            """, null, ("$target", target));
        using var reader = command.ExecuteReader();
        var choices = new List<MemoryChoice>();
        while (reader.Read())
            choices.Add(new(reader.GetInt32(0), reader.GetInt32(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4)));
        return choices;
    }

    public void SetMemoryReference(int target, int memoryId, bool enabled)
    {
        using var db = Open();
        var sql = enabled ? """
            INSERT OR IGNORE INTO MemoryReferences (TargetConversationId, SourceMemoryEntryId)
            SELECT $target, Id FROM CurrentMemories WHERE Id = $memory AND ConversationId <> $target AND Attribute NOT LIKE 'state:%'
            """ : """
            DELETE FROM MemoryReferences WHERE TargetConversationId = $target AND SourceMemoryEntryId = $memory
            """;
        using var tx = db.BeginTransaction();
        using var command = Command(db, sql, tx, ("$target", target), ("$memory", memoryId));
        if (command.ExecuteNonQuery() > 0)
            TouchRevision(db, tx, target);
        tx.Commit();
    }

    public IReadOnlyList<MemoryFact> ReadRecallCandidates(int id) =>
        ReadMemoryCandidates(id).Select(candidate => candidate.Fact).ToArray();

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, SqliteTransaction? transaction = null,
        params (string Name, object Value)[] parameters)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command;
    }

    private static long Timestamp() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static string NormalizeTitle(string title)
    {
        title = title.Trim();
        if (title.Length is < 1 or > MaxTitleLength)
            throw new InvalidOperationException("会话标题须为 1 至 100 个字符。");
        return title;
    }
}
