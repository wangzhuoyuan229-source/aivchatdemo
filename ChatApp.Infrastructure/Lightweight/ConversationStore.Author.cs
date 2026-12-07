using System.Text.Json;
using ChatApp.Core.Lightweight;
using Microsoft.Data.Sqlite;

namespace ChatApp.Infrastructure.Lightweight;

public sealed partial class ConversationStore
{
    private const int CurrentSchemaVersion = 6;

    private static void BackupBeforeUpgrade(SqliteConnection db, string path)
    {
        using var version = Command(db, "PRAGMA user_version");
        using var tables = Command(db, "SELECT 1 FROM sqlite_master WHERE name = 'Conversations'");
        if (Convert.ToInt32(version.ExecuteScalar()) >= CurrentSchemaVersion || tables.ExecuteScalar() is null)
            return;

        var backupPath = path + ".pre-upgrade-" + Guid.NewGuid().ToString("N") + ".bak";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (new FileStream(backupPath, options)) { }
        using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backupPath, Pooling = false }.ToString());
        backup.Open();
        db.BackupDatabase(backup);
    }

    private static void Upgrade(SqliteConnection db, SqliteTransaction tx)
    {
        using var version = Command(db, "PRAGMA user_version", tx);
        var current = Convert.ToInt32(version.ExecuteScalar());
        if (current == CurrentSchemaVersion)
            return;
        if (current < 0 || current > CurrentSchemaVersion)
            throw new InvalidOperationException("此数据库需用更新版本的 ChatApp 打开。");
        if (current == 0)
            UpgradeAuthorMode(db, tx);
        if (current <= 1)
            UpgradeStoryReplies(db, tx);
        if (current <= 2)
            UpgradeConversationTitles(db, tx);
        if (current <= 3)
        {
            using var evidence = Command(db, "ALTER TABLE MemoryEntries ADD COLUMN EvidenceVersion INTEGER", tx);
            evidence.ExecuteNonQuery();
        }
        if (current <= 4)
        {
            using var manual = Command(db, """
                ALTER TABLE MemoryEntries ADD COLUMN Manual INTEGER NOT NULL DEFAULT 0;
                ALTER TABLE MemoryEntries ADD COLUMN Locked INTEGER NOT NULL DEFAULT 0;
                """, tx);
            manual.ExecuteNonQuery();
        }
        using var forget = Command(db, """
            ALTER TABLE Conversations ADD COLUMN ForgottenThrough INTEGER NOT NULL DEFAULT 0;
            PRAGMA user_version = 6;
            """, tx);
        forget.ExecuteNonQuery();
    }

    private static void UpgradeAuthorMode(SqliteConnection db, SqliteTransaction tx)
    {
        using var upgrade = Command(db, """
            ALTER TABLE Conversations ADD COLUMN Mode INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE Conversations ADD COLUMN Revision INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE Messages ADD COLUMN IsEffective INTEGER NOT NULL DEFAULT 1;
            ALTER TABLE Messages ADD COLUMN Director INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE Messages ADD COLUMN Sources TEXT NOT NULL DEFAULT '[]';

            ALTER TABLE MemoryReferences RENAME TO PreviousMemoryReferences;
            ALTER TABLE MemoryEntries RENAME TO PreviousMemoryEntries;
            CREATE TABLE MemoryEntries (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                ConversationId INTEGER NOT NULL REFERENCES Conversations(Id),
                Content TEXT NOT NULL,
                Keywords TEXT NOT NULL,
                ThroughMessageId INTEGER,
                Subject TEXT NOT NULL DEFAULT '',
                Attribute TEXT NOT NULL DEFAULT '',
                Evidence INTEGER NOT NULL DEFAULT 0,
                IsEffective INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX MemoryEntries_Conversation ON MemoryEntries(ConversationId, Subject, Attribute, Id);
            INSERT INTO MemoryEntries (Id, ConversationId, Content, Keywords)
            SELECT Id, ConversationId, Content, Keywords FROM PreviousMemoryEntries;
            CREATE TABLE MemoryReferences (
                TargetConversationId INTEGER NOT NULL REFERENCES Conversations(Id) ON DELETE CASCADE,
                SourceMemoryEntryId INTEGER NOT NULL REFERENCES MemoryEntries(Id) ON DELETE CASCADE,
                PRIMARY KEY(TargetConversationId, SourceMemoryEntryId)
            );
            INSERT INTO MemoryReferences SELECT * FROM PreviousMemoryReferences;
            DROP TABLE PreviousMemoryReferences;
            DROP TABLE PreviousMemoryEntries;
            CREATE TABLE MemoryInheritance (
                TargetConversationId INTEGER NOT NULL REFERENCES Conversations(Id),
                SourceConversationId INTEGER NOT NULL REFERENCES Conversations(Id),
                CHECK (TargetConversationId <> SourceConversationId),
                PRIMARY KEY (TargetConversationId, SourceConversationId)
            );
            CREATE TABLE ReplyMemorySources (
                ReplyId INTEGER NOT NULL REFERENCES Messages(Id),
                MemoryId INTEGER NOT NULL REFERENCES MemoryEntries(Id),
                PRIMARY KEY (ReplyId, MemoryId)
            );
            CREATE TABLE StoryProfiles (
                ConversationId INTEGER PRIMARY KEY REFERENCES Conversations(Id),
                UserCharacter TEXT NOT NULL,
                Setting TEXT NOT NULL
            );
            CREATE TABLE ConversationCharacters (
                ConversationId INTEGER NOT NULL REFERENCES Conversations(Id),
                Name TEXT NOT NULL COLLATE NOCASE,
                Notes TEXT NOT NULL,
                BlockReturn INTEGER NOT NULL,
                SourceUrl TEXT NOT NULL,
                PRIMARY KEY (ConversationId, Name)
            );
            CREATE VIEW CurrentMemories AS
            SELECT m.* FROM MemoryEntries m
            WHERE m.IsEffective = 1 AND (m.Subject = '' OR NOT EXISTS (
                SELECT 1 FROM MemoryEntries n
                WHERE n.IsEffective = 1 AND n.ConversationId = m.ConversationId
                  AND n.Subject = m.Subject AND n.Attribute = m.Attribute AND n.Id > m.Id
            ));
            INSERT INTO ReplyMemorySources
            SELECT msg.Id, ref.SourceMemoryEntryId FROM Messages msg
            JOIN MemoryReferences ref ON ref.TargetConversationId = msg.ConversationId WHERE msg.IsAssistant = 1;
            UPDATE MemoryEntries SET IsEffective = 0
            WHERE ConversationId IN (SELECT TargetConversationId FROM MemoryReferences);
            DELETE FROM ConversationSummaries WHERE ConversationId IN (SELECT TargetConversationId FROM MemoryReferences);
            DELETE FROM MemoryCursors WHERE ConversationId IN (SELECT TargetConversationId FROM MemoryReferences);
            PRAGMA user_version = 1;
            """, tx);
        upgrade.ExecuteNonQuery();
    }

    private const string IsExternalGranted = """
        (EXISTS (SELECT 1 FROM MemoryReferences r WHERE r.TargetConversationId = $id AND r.SourceMemoryEntryId = m.Id)
         OR EXISTS (SELECT 1 FROM MemoryInheritance h WHERE h.TargetConversationId = $id AND h.SourceConversationId = m.ConversationId))
        """;

    public IReadOnlyList<MemoryCandidate> ReadMemoryCandidates(int id, int throughId = int.MaxValue)
    {
        using var db = Open();
        using var query = Command(db, $"""
            SELECT m.Id, m.ConversationId, m.Content, m.Keywords, m.Subject, m.Attribute, m.Evidence, m.EvidenceVersion, m.Manual
            FROM MemoryEntries m
            WHERE m.IsEffective = 1 AND (m.ConversationId = $id AND COALESCE(m.ThroughMessageId, 0) <= $through
                AND ($through = 2147483647 OR m.ThroughMessageId IS NOT NULL)
                OR m.ConversationId <> $id AND m.Attribute NOT LIKE 'state:%' AND {IsExternalGranted})
              AND (m.Subject = '' OR NOT EXISTS (
                SELECT 1 FROM MemoryEntries n WHERE n.IsEffective = 1 AND n.ConversationId = m.ConversationId
                  AND n.Subject = m.Subject AND n.Attribute = m.Attribute AND n.Id > m.Id
                  AND (m.ConversationId <> $id OR COALESCE(n.ThroughMessageId, 0) <= $through)
              ))
            ORDER BY m.Id DESC
            """, null, ("$id", id), ("$through", throughId));
        using var reader = query.ExecuteReader();
        var candidates = new List<MemoryCandidate>();
        while (reader.Read())
            candidates.Add(new(reader.GetInt32(0), reader.GetInt32(1), new(reader.GetString(2),
                JsonSerializer.Deserialize<string[]>(reader.GetString(3)) ?? [], reader.GetString(4), reader.GetString(5), reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7)), reader.GetBoolean(8)));
        return candidates;
    }

    public bool MatchesRevokedMemoryTopic(int id, string query)
    {
        if (query.Length == 0)
            return false;
        using var db = Open();
        using var command = Command(db, $"""
            SELECT EXISTS (
                SELECT 1 FROM ReplyMemorySources dependency
                JOIN Messages reply ON reply.Id = dependency.ReplyId
                JOIN MemoryEntries m ON m.Id = dependency.MemoryId
                JOIN json_each(m.Keywords) keyword
                WHERE reply.ConversationId = $id AND reply.IsEffective = 1 AND m.ConversationId <> $id
                  AND keyword.type = 'text' AND length(keyword.value) >= 2
                  AND instr(lower($query), lower(keyword.value)) > 0
                  AND NOT EXISTS (SELECT 1 FROM CurrentMemories current
                    WHERE current.Id = m.Id AND {IsExternalGranted}))
            """, null, ("$id", id), ("$query", query));
        return Convert.ToInt32(command.ExecuteScalar()) == 1;
    }

    public IReadOnlyDictionary<int, int[]> ReadReplyDependencies(int id)
    {
        using var db = Open();
        using var query = Command(db, """
            SELECT d.ReplyId, d.MemoryId FROM ReplyMemorySources d
            JOIN Messages msg ON msg.Id = d.ReplyId WHERE msg.ConversationId = $id AND msg.IsEffective = 1
            """, null, ("$id", id));
        using var reader = query.ExecuteReader();
        var pairs = new List<(int reply, int memory)>();
        while (reader.Read())
            pairs.Add((reader.GetInt32(0), reader.GetInt32(1)));
        return pairs.GroupBy(pair => pair.reply).ToDictionary(group => group.Key, group => group.Select(pair => pair.memory).ToArray());
    }

    public IReadOnlyList<MemorySource> ListInheritanceSources(int id)
    {
        using var db = Open();
        using var query = Command(db, """
            SELECT c.Id, c.Title, h.TargetConversationId IS NOT NULL FROM Conversations c
            LEFT JOIN MemoryInheritance h ON h.SourceConversationId = c.Id AND h.TargetConversationId = $id
            WHERE c.Id <> $id AND (c.IsHidden = 0 OR h.TargetConversationId IS NOT NULL)
            ORDER BY c.UpdatedAt DESC, c.Id DESC
            """, null, ("$id", id));
        using var reader = query.ExecuteReader();
        var sources = new List<MemorySource>();
        while (reader.Read())
            sources.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2)));
        return sources;
    }

    public void SetInheritance(int target, int source, bool enabled)
    {
        if (target == source)
            throw new InvalidOperationException("请选择其他会话。");
        using var db = Open();
        using var tx = db.BeginTransaction();
        var sql = enabled
            ? "INSERT OR IGNORE INTO MemoryInheritance VALUES ($target, $source)"
            : "DELETE FROM MemoryInheritance WHERE TargetConversationId = $target AND SourceConversationId = $source";
        using var change = Command(db, sql, tx, ("$target", target), ("$source", source));
        var changed = change.ExecuteNonQuery();
        if (!enabled)
        {
            using var clear = Command(db, """
                DELETE FROM MemoryReferences
                WHERE TargetConversationId = $target AND SourceMemoryEntryId IN (
                    SELECT Id FROM MemoryEntries WHERE ConversationId = $source)
                """, tx, ("$target", target), ("$source", source));
            changed += clear.ExecuteNonQuery();
        }
        if (changed > 0)
            TouchRevision(db, tx, target);
        tx.Commit();
    }

    private static void TouchRevision(SqliteConnection db, SqliteTransaction tx, int id)
    {
        using var command = Command(db, "UPDATE Conversations SET Revision = Revision + 1 WHERE Id = $id", tx, ("$id", id));
        command.ExecuteNonQuery();
    }

    public void ValidateContext(int id, int revision, IReadOnlyCollection<int> externalIds)
    {
        using var db = Open();
        using var tx = db.BeginTransaction(deferred: true);
        using var read = Command(db, "SELECT Revision FROM Conversations WHERE Id = $id AND IsHidden = 0", tx, ("$id", id));
        if (read.ExecuteScalar() is not long current || current != revision)
            throw ContextChanged();
        ValidateDependencies(db, tx, id, externalIds);
    }

    private static void ValidateDependencies(SqliteConnection db, SqliteTransaction tx, int id, IReadOnlyCollection<int> externalIds)
    {
        if (externalIds.Count == 0)
            return;
        using var query = Command(db, $"""
            SELECT COUNT(*) FROM CurrentMemories m
            JOIN json_each($sources) s ON s.value = m.Id
            WHERE m.ConversationId <> $id AND {IsExternalGranted}
            """, tx, ("$id", id), ("$sources", JsonSerializer.Serialize(externalIds)));
        if (Convert.ToInt32(query.ExecuteScalar()) != externalIds.Count)
            throw ContextChanged();
    }

    public int CommitTurn(int id, int expectedLast, int? revision, string input, string reply, bool director,
        IReadOnlyCollection<int> externalIds, IReadOnlyList<LoreArticle> articles, int? replaceUserId = null,
        bool continuation = false, bool pending = false)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        GuardTurn(db, tx, id, expectedLast, revision);
        ValidateDependencies(db, tx, id, externalIds);
        if (replaceUserId is int user)
            InvalidateTurn(db, tx, id, user, expectedLast);
        using (var confirm = Command(db, "UPDATE Messages SET Pending = 0 WHERE ConversationId = $id AND Pending = 1 AND IsEffective = 1", tx, ("$id", id)))
            confirm.ExecuteNonQuery();
        if (!continuation)
        {
            using var userMessage = Command(db, """
                INSERT INTO Messages (ConversationId, IsAssistant, Content, Director) VALUES ($id, 0, $input, $director)
                """, tx, ("$id", id), ("$input", input), ("$director", director));
            userMessage.ExecuteNonQuery();
        }
        using var add = Command(db, """
            INSERT INTO Messages (ConversationId, IsAssistant, Content, Sources, Continuation, Pending, GenerationInput)
            VALUES ($id, 1, $reply, $sources, $continuation, $pending, $input) RETURNING Id
            """, tx, ("$id", id), ("$continuation", continuation), ("$pending", pending), ("$input", pending || continuation ? input : (object)DBNull.Value), ("$reply", reply),
            ("$sources", JsonSerializer.Serialize(articles.Select(article => article with { Extract = "" }))));
        var end = Convert.ToInt32(add.ExecuteScalar());
        using var dependencies = Command(db, """
            INSERT INTO ReplyMemorySources (ReplyId, MemoryId) SELECT $end, value FROM json_each($ids)
            """, tx, ("$end", end), ("$ids", JsonSerializer.Serialize(externalIds)));
        dependencies.ExecuteNonQuery();
        RefreshTitleDraft(db, tx, id);
        tx.Commit();
        return end;
    }

    public void WithdrawTurn(int id, int expectedLast)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        GuardTurn(db, tx, id, expectedLast, null);
        using var user = Command(db, """
            SELECT Id FROM Messages WHERE ConversationId = $id AND IsEffective = 1 AND Id < $end ORDER BY Id DESC LIMIT 1
            """, tx, ("$id", id), ("$end", expectedLast));
        using var continuation = Command(db, "SELECT Continuation FROM Messages WHERE Id = $end", tx, ("$end", expectedLast));
        if (Convert.ToInt32(continuation.ExecuteScalar()) == 1)
        {
            using var remove = Command(db, "UPDATE Messages SET IsEffective = 0 WHERE Id = $end", tx, ("$end", expectedLast));
            remove.ExecuteNonQuery();
            InvalidateDerived(db, tx, id, expectedLast);
            using var reopen = Command(db, """
                UPDATE Messages SET Pending = 1 WHERE Id = $last AND IsAssistant = 1 AND GenerationInput IS NOT NULL
                """, tx, ("$last", Convert.ToInt32(user.ExecuteScalar())));
            if (reopen.ExecuteNonQuery() == 1)
                InvalidateDerived(db, tx, id, Convert.ToInt32(user.ExecuteScalar()));
        }
        else
            InvalidateTurn(db, tx, id, Convert.ToInt32(user.ExecuteScalar()), expectedLast);
        RefreshTitleDraft(db, tx, id);
        tx.Commit();
    }

    private static void GuardTurn(SqliteConnection db, SqliteTransaction tx, int id, int expectedLast, int? revision)
    {
        using var touch = Command(db, """
            UPDATE Conversations SET UpdatedAt = $now, Revision = Revision + 1
            WHERE Id = $id AND IsHidden = 0 AND ($revision IS NULL OR Revision = $revision)
              AND $last = COALESCE((SELECT MAX(Id) FROM Messages WHERE ConversationId = $id AND IsEffective = 1), 0)
            """, tx, ("$id", id), ("$last", expectedLast), ("$now", Timestamp()), ("$revision", (object?)revision ?? DBNull.Value));
        if (touch.ExecuteNonQuery() != 1)
            throw ContextChanged();
    }

    private static void InvalidateTurn(SqliteConnection db, SqliteTransaction tx, int id, int user, int end)
    {
        using var pair = Command(db, """
            SELECT COUNT(*) FROM Messages WHERE ConversationId = $id AND IsEffective = 1 AND Id >= $user AND Id <= $end
              AND ((Id = $user AND IsAssistant = 0) OR (Id = $end AND IsAssistant = 1))
              AND NOT EXISTS (SELECT 1 FROM Messages WHERE ConversationId = $id AND IsEffective = 1 AND Id > $user AND Id < $end)
            """, tx, ("$id", id), ("$user", user), ("$end", end));
        if (Convert.ToInt32(pair.ExecuteScalar()) != 2)
            throw ContextChanged();
        using var invalidate = Command(db, """
            UPDATE Messages SET IsEffective = 0 WHERE ConversationId = $id AND Id IN ($user, $end)
            """, tx, ("$id", id), ("$user", user), ("$end", end));
        invalidate.ExecuteNonQuery();

        ReopenPreviousReply(db, tx, id);
        InvalidateDerived(db, tx, id, user);
    }

    private static void ReopenPreviousReply(SqliteConnection db, SqliteTransaction tx, int id)
    {
        using var reopen = Command(db, """
            UPDATE Messages SET Pending = 1
            WHERE Id = (SELECT MAX(Id) FROM Messages WHERE ConversationId = $id AND IsEffective = 1)
                AND IsAssistant = 1 AND GenerationInput IS NOT NULL RETURNING Id
            """, tx, ("$id", id));
        if (reopen.ExecuteScalar() is long previous)
            InvalidateDerived(db, tx, id, checked((int)previous));
    }

    private static void InvalidateDerived(SqliteConnection db, SqliteTransaction tx, int id, int user)
    {
        using var reset = Command(db, """
            DELETE FROM ConversationSummaries WHERE ConversationId = $id AND ThroughMessageId >= $user;
            UPDATE MemoryCursors SET ThroughMessageId =
                COALESCE((SELECT MAX(ThroughMessageId) FROM MemoryEntries WHERE ConversationId = $id AND IsEffective = 1 AND ThroughMessageId < $user), 0)
            WHERE ConversationId = $id AND ThroughMessageId >= $user;
            UPDATE MemoryEntries SET IsEffective = 0
            WHERE ConversationId = $id AND (ThroughMessageId IS NULL OR ThroughMessageId >= $user);
            """, tx, ("$id", id), ("$user", user));
        reset.ExecuteNonQuery();
    }

    private static InvalidOperationException ContextChanged() => new("会话或记忆来源已变化，请重新打开会话后再试。");
}
