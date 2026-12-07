using ChatApp.Core.Lightweight;
using Microsoft.Data.Sqlite;

namespace ChatApp.Infrastructure.Lightweight;

public sealed partial class ConversationStore
{
    private static void UpgradeConversationTitles(SqliteConnection db, SqliteTransaction tx)
    {
        using var command = Command(db, """
            ALTER TABLE Conversations ADD COLUMN CreatedAt INTEGER;
            ALTER TABLE Conversations ADD COLUMN TitleState INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE ConversationTitleJobs (
                ConversationId INTEGER PRIMARY KEY REFERENCES Conversations(Id),
                UserId INTEGER REFERENCES Messages(Id),
                ReplyId INTEGER REFERENCES Messages(Id),
                SelectedVersion INTEGER NOT NULL,
                Generation INTEGER NOT NULL,
                Attempts INTEGER NOT NULL
            );
            PRAGMA user_version = 3;
            """, tx);
        command.ExecuteNonQuery();
    }

    // A generated reply may depend on gated sources even though it is safe to display locally.
    // Its text cannot become part of a permanent title in that case.
    private const string TitleUserText = """
        CASE WHEN u.Director = 0 AND u.Id > (SELECT ForgottenThrough FROM Conversations WHERE Id = u.ConversationId) THEN NULLIF(TRIM(u.Content, char(9, 10, 13, 32, 160, 12288)), '') END
        """;
    private const string TitleReplyText = """
        CASE WHEN r.Sources = '[]' AND r.Id > (SELECT ForgottenThrough FROM Conversations WHERE Id = r.ConversationId)
            AND NOT EXISTS (SELECT 1 FROM ReplyMemorySources WHERE ReplyId = r.Id)
            THEN NULLIF(TRIM(r.Content, char(9, 10, 13, 32, 160, 12288)), '') END
        """;

    private static void RefreshTitleDraft(SqliteConnection db, SqliteTransaction tx, int id)
    {
        using var update = Command(db, $"""
            WITH pair AS (
                SELECT u.Id AS UserId, r.Id AS ReplyId, r.SelectedVersion
                FROM Messages r JOIN Messages u ON u.Id = (
                    SELECT Id FROM Messages
                    WHERE ConversationId = $id AND IsEffective = 1 AND Id < r.Id ORDER BY Id DESC LIMIT 1
                )
                WHERE r.ConversationId = $id AND r.IsEffective = 1 AND r.IsAssistant = 1 AND r.Continuation = 0
                  AND u.IsAssistant = 0 AND (({TitleUserText}) IS NOT NULL OR ({TitleReplyText}) IS NOT NULL)
                ORDER BY r.Id LIMIT 1
            )
            INSERT INTO ConversationTitleJobs (ConversationId, UserId, ReplyId, SelectedVersion, Generation, Attempts)
            SELECT c.Id, p.UserId, p.ReplyId, COALESCE(p.SelectedVersion, 0), 1, 0
            FROM Conversations c LEFT JOIN pair p ON 1 = 1
            WHERE c.Id = $id AND c.TitleState = $pending
            ON CONFLICT(ConversationId) DO UPDATE SET
                UserId = excluded.UserId, ReplyId = excluded.ReplyId, SelectedVersion = excluded.SelectedVersion,
                Generation = Generation + 1, Attempts = 0
            WHERE UserId IS NOT excluded.UserId OR ReplyId IS NOT excluded.ReplyId
                OR SelectedVersion <> excluded.SelectedVersion
            """, tx, ("$id", id), ("$pending", (int)ConversationTitleState.Pending));
        update.ExecuteNonQuery();
    }

    private const string ActiveTitleJobs = """
        FROM ConversationTitleJobs j JOIN Conversations c ON c.Id = j.ConversationId
        WHERE c.IsHidden = 0 AND c.TitleState = $pending AND j.ReplyId IS NOT NULL
        """;

    public IReadOnlyList<int> ListPendingTitles()
    {
        using var db = Open();
        using var command = Command(db, $"SELECT c.Id {ActiveTitleJobs}", null,
            ("$pending", (int)ConversationTitleState.Pending));
        using var reader = command.ExecuteReader();
        var ids = new List<int>();
        while (reader.Read())
            ids.Add(reader.GetInt32(0));
        return ids;
    }

    public ConversationTitleDraft? ReadTitleDraft(int id)
    {
        using var db = Open();
        using var command = Command(db, $"""
            SELECT j.Generation, j.Attempts, {TitleUserText}, {TitleReplyText}
            FROM ConversationTitleJobs j JOIN Conversations c ON c.Id = j.ConversationId
            JOIN Messages u ON u.Id = j.UserId AND u.IsEffective = 1
            JOIN Messages r ON r.Id = j.ReplyId AND r.IsEffective = 1 AND r.SelectedVersion = j.SelectedVersion
            WHERE c.Id = $id AND c.IsHidden = 0 AND c.TitleState = $pending
            """, null, ("$id", id), ("$pending", (int)ConversationTitleState.Pending));
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new(id, reader.GetInt32(0), reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    public bool TryReserveTitleAttempt(ConversationTitleDraft draft)
    {
        using var db = Open();
        using var command = Command(db, $"""
            UPDATE ConversationTitleJobs SET Attempts = Attempts + 1
            WHERE ConversationId = $id AND Generation = $generation AND Attempts = $attempts AND Attempts < 2
                AND ConversationId IN (SELECT c.Id {ActiveTitleJobs})
            """, null, ("$id", draft.ConversationId), ("$generation", draft.Generation),
            ("$attempts", draft.Attempts), ("$pending", (int)ConversationTitleState.Pending));
        return command.ExecuteNonQuery() == 1;
    }

    public bool TryFinishTitle(ConversationTitleDraft draft, string? title)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var find = Command(db, $"""
            SELECT c.Title {ActiveTitleJobs} AND c.Id = $id AND j.Generation = $generation
                AND j.Attempts = $attempts AND ($failed = 0 OR j.Attempts >= 2)
            """, tx, ("$id", draft.ConversationId), ("$generation", draft.Generation), ("$attempts", draft.Attempts),
            ("$pending", (int)ConversationTitleState.Pending), ("$failed", title is null));
        if (find.ExecuteScalar() is not string currentTitle)
            return false;

        var nextTitle = title is null ? currentTitle : NormalizeTitle(title);
        if (nextTitle != currentTitle)
            nextTitle = AvailableTitle(db, tx, nextTitle);
        using var update = Command(db, "UPDATE Conversations SET Title = $title, TitleState = $state WHERE Id = $id",
            tx, ("$title", nextTitle), ("$id", draft.ConversationId),
            ("$state", (int)(title is null ? ConversationTitleState.Failed : ConversationTitleState.Automatic)));
        update.ExecuteNonQuery();
        using var cleanup = Command(db, "DELETE FROM ConversationTitleJobs WHERE ConversationId = $id", tx,
            ("$id", draft.ConversationId));
        cleanup.ExecuteNonQuery();
        tx.Commit();
        return title is not null;
    }
}
