using System.Text.Json;
using ChatApp.Core.Lightweight;
using Microsoft.Data.Sqlite;

namespace ChatApp.Infrastructure.Lightweight;

public sealed partial class ConversationStore
{
    private static void UpgradeStoryReplies(SqliteConnection db, SqliteTransaction tx)
    {
        using var upgrade = Command(db, """
            ALTER TABLE Messages ADD COLUMN Archived INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE Messages ADD COLUMN Pending INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE Messages ADD COLUMN Continuation INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE Messages ADD COLUMN GenerationInput TEXT;
            ALTER TABLE Messages ADD COLUMN SelectedVersion INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE ReplyVersions (
                MessageId INTEGER NOT NULL REFERENCES Messages(Id),
                Number INTEGER NOT NULL,
                Content TEXT NOT NULL,
                Sources TEXT NOT NULL,
                Dependencies TEXT NOT NULL,
                PRIMARY KEY (MessageId, Number)
            );
            UPDATE Messages SET Archived = 1, IsEffective = 0
                WHERE IsEffective = 1 AND ConversationId IN (SELECT Id FROM Conversations WHERE Mode = 0);
            DELETE FROM ConversationSummaries
                WHERE ConversationId IN (SELECT Id FROM Conversations WHERE Mode = 0)
                   OR ConversationId IN (
                       SELECT msg.ConversationId FROM ReplyMemorySources d
                       JOIN Messages msg ON msg.Id = d.ReplyId JOIN MemoryEntries m ON m.Id = d.MemoryId
                       WHERE m.ConversationId IN (SELECT Id FROM Conversations WHERE Mode = 0));
            DELETE FROM MemoryCursors WHERE ConversationId IN (SELECT Id FROM Conversations WHERE Mode = 0);
            UPDATE MemoryEntries SET IsEffective = 0 WHERE ConversationId IN (SELECT Id FROM Conversations WHERE Mode = 0);
            UPDATE Conversations SET Mode = 1;
            PRAGMA user_version = 2;
            """, tx);
        upgrade.ExecuteNonQuery();
    }

    public IReadOnlyList<ReplyVersion> ReadReplyVersions(int messageId)
    {
        using var db = Open();
        using var query = Command(db, $"""
            SELECT v.Number, v.Content, v.Number = msg.SelectedVersion FROM ReplyVersions v
            JOIN Messages msg ON msg.Id = v.MessageId
            WHERE msg.Id = $id AND msg.IsEffective = 1
              AND (v.Number = msg.SelectedVersion OR NOT EXISTS (
                SELECT 1 FROM json_each(v.Dependencies) d WHERE NOT EXISTS (
                  SELECT 1 FROM CurrentMemories m WHERE m.Id = d.value AND m.ConversationId <> msg.ConversationId
                    AND {IsExternalGranted.Replace("$id", "msg.ConversationId", StringComparison.Ordinal)}
                )
              ))
            ORDER BY v.Number
            """, null, ("$id", messageId));
        using var reader = query.ExecuteReader();
        var versions = new List<ReplyVersion>();
        while (reader.Read())
            versions.Add(new(reader.GetInt32(0), reader.GetString(1), reader.GetBoolean(2)));
        return versions;
    }

    public void AddReplyVersion(int id, int messageId, int revision, string content,
        IReadOnlyCollection<int> dependencies, IReadOnlyList<LoreArticle> articles)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        GuardTurn(db, tx, id, messageId, revision);
        RequirePendingReply(db, tx, messageId);
        ValidateDependencies(db, tx, id, dependencies);
        using var add = Command(db, """
            INSERT OR IGNORE INTO ReplyVersions
                SELECT Id, 0, Content, Sources, COALESCE(
                    (SELECT json_group_array(MemoryId) FROM ReplyMemorySources WHERE ReplyId = $mid), '[]')
                FROM Messages WHERE Id = $mid;
            INSERT INTO ReplyVersions
                SELECT $mid, MAX(Number) + 1, $content, $sources, $dependencies
                FROM ReplyVersions WHERE MessageId = $mid RETURNING Number;
            """, tx, ("$mid", messageId), ("$content", content),
            ("$sources", JsonSerializer.Serialize(articles.Select(article => article with { Extract = "" }))),
            ("$dependencies", JsonSerializer.Serialize(dependencies)));
        var number = Convert.ToInt32(add.ExecuteScalar());
        ApplyReplyVersion(db, tx, id, messageId, number);
        tx.Commit();
    }

    public void SelectReplyVersion(int id, int messageId, int number)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        GuardTurn(db, tx, id, messageId, null);
        RequirePendingReply(db, tx, messageId);
        ApplyReplyVersion(db, tx, id, messageId, number);
        tx.Commit();
    }

    public int ReadConfirmedTail(int id)
    {
        using var db = Open();
        using var query = Command(db, """
            SELECT COALESCE(MAX(Id), 0) FROM Messages
            WHERE ConversationId = $id AND IsEffective = 1 AND IsAssistant = 1 AND Pending = 0
            """, null, ("$id", id));
        return Convert.ToInt32(query.ExecuteScalar());
    }

    private static void RequirePendingReply(SqliteConnection db, SqliteTransaction tx, int messageId)
    {
        using var query = Command(db, "SELECT Pending FROM Messages WHERE Id = $mid AND IsAssistant = 1", tx, ("$mid", messageId));
        if (Convert.ToInt32(query.ExecuteScalar()) != 1)
            throw ContextChanged();
    }

    private static void ApplyReplyVersion(SqliteConnection db, SqliteTransaction tx, int id, int messageId, int number)
    {
        using var source = Command(db, "SELECT Dependencies FROM ReplyVersions WHERE MessageId = $mid AND Number = $number",
            tx, ("$mid", messageId), ("$number", number));
        if (source.ExecuteScalar() is not string dependencies)
            throw ContextChanged();
        ValidateDependencies(db, tx, id, JsonSerializer.Deserialize<int[]>(dependencies) ?? []);
        using var select = Command(db, """
            UPDATE Messages SET SelectedVersion = $number,
                Content = (SELECT Content FROM ReplyVersions WHERE MessageId = $mid AND Number = $number),
                Sources = (SELECT Sources FROM ReplyVersions WHERE MessageId = $mid AND Number = $number)
            WHERE Id = $mid;
            DELETE FROM ReplyMemorySources WHERE ReplyId = $mid;
            INSERT INTO ReplyMemorySources SELECT $mid, value FROM json_each($deps);
            """, tx, ("$mid", messageId), ("$number", number), ("$deps", dependencies));
        select.ExecuteNonQuery();
        RefreshTitleDraft(db, tx, id);
    }
}
