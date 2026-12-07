using System.Text.Json;
using ChatApp.Core.Lightweight;

namespace ChatApp.Infrastructure.Lightweight;

public sealed partial class ConversationStore
{
    public IReadOnlyList<LocalMemory> ListLocalMemoryHistory(int id)
    {
        using var db = Open();
        using var query = Command(db, """
            SELECT m.Id, m.Content, m.Keywords, m.Subject, m.Attribute, m.Evidence, m.EvidenceVersion,
                current.Id IS NOT NULL, m.Manual, m.Locked
            FROM MemoryEntries m LEFT JOIN CurrentMemories current ON current.Id = m.Id
            WHERE m.ConversationId = $id AND m.IsEffective = 1
            ORDER BY current.Id IS NULL, m.Id DESC
            """, null, ("$id", id));
        using var reader = query.ExecuteReader();
        var memories = new List<LocalMemory>();
        while (reader.Read())
        {
            var fact = new MemoryFact(reader.GetString(1), JsonSerializer.Deserialize<string[]>(reader.GetString(2)) ?? [],
                reader.GetString(3), reader.GetString(4), reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetInt32(6));
            memories.Add(new(reader.GetInt32(0), fact, reader.GetBoolean(7), reader.GetBoolean(8), reader.GetBoolean(9)));
        }
        return memories;
    }

    public int CorrectLocalMemory(int id, int memoryId, string correction)
    {
        correction = correction.Trim();
        if (correction.Length is < 2 or > 180)
            throw new InvalidOperationException("记忆内容须为 2 至 180 个字符。");

        using var db = Open();
        using var tx = db.BeginTransaction();
        using var qualify = Command(db, """
            UPDATE MemoryEntries SET Subject = '_local:' || Id, Attribute = 'fact'
            WHERE Id = $memory AND ConversationId = $id AND IsEffective = 1 AND Subject = ''
            """, tx, ("$id", id), ("$memory", memoryId));
        qualify.ExecuteNonQuery();
        using var revise = Command(db, """
            INSERT INTO MemoryEntries (ConversationId, Content, Keywords, ThroughMessageId, Subject, Attribute,
                Evidence, EvidenceVersion, Manual, Locked)
            SELECT m.ConversationId, $text, m.Keywords, m.ThroughMessageId, m.Subject, m.Attribute,
                m.Evidence, m.EvidenceVersion, 1, m.Locked
            FROM CurrentMemories m JOIN Conversations c ON c.Id = m.ConversationId
            WHERE m.Id = $memory AND c.Id = $id AND c.IsHidden = 0
            RETURNING Id
            """, tx, ("$id", id), ("$memory", memoryId), ("$text", correction));
        if (revise.ExecuteScalar() is not long revision)
            throw ContextChanged();
        TouchRevision(db, tx, id);
        tx.Commit();
        return checked((int)revision);
    }

    public void SetLocalMemoryLock(int id, int memoryId, bool locked)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var update = Command(db, """
            UPDATE MemoryEntries SET Locked = $locked
            WHERE Id = $memory AND ConversationId = $id AND IsEffective = 1
              AND EXISTS (SELECT 1 FROM Conversations WHERE Id = $id AND IsHidden = 0)
            """, tx, ("$id", id), ("$memory", memoryId), ("$locked", locked));
        if (update.ExecuteNonQuery() != 1)
            throw ContextChanged();
        TouchRevision(db, tx, id);
        tx.Commit();
    }
    public void ForgetLocalMemory(int id, int memoryId)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var qualify = Command(db, """
            SELECT Content, Subject, Attribute, Evidence FROM MemoryEntries
            WHERE Id = $memory AND ConversationId = $id AND IsEffective = 1
              AND EXISTS (SELECT 1 FROM Conversations WHERE Id = $id AND IsHidden = 0)
            """, tx, ("$id", id), ("$memory", memoryId));
        string text, subject, attribute;
        int evidence;
        using (var reader = qualify.ExecuteReader())
        {
            if (!reader.Read())
                throw ContextChanged();
            (text, subject, attribute, evidence) = (reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetInt32(3));
        }
        // Earlier replies can contain indirect retellings. Keep the transcript
        // visible locally and only carry forward facts with independent user evidence.
        using var forget = Command(db, """
            UPDATE Conversations SET ForgottenThrough = MAX(ForgottenThrough, COALESCE(
                (SELECT MAX(Id) FROM Messages WHERE ConversationId = $id), 0))
            WHERE Id = $id;
            UPDATE MemoryEntries SET IsEffective = 0
            WHERE ConversationId = $id AND IsEffective = 1 AND (
                Id = $memory OR ($subject <> '' AND Subject = $subject AND Attribute = $attribute)
                OR instr(Content, $text) > 0 OR instr($text, Content) > 0
                OR ($evidence > 0 AND Evidence = $evidence)
                OR EXISTS (
                    SELECT 1 FROM MemoryEntries removed
                    JOIN json_each(removed.Keywords) term
                    JOIN json_each(MemoryEntries.Keywords) candidate ON candidate.value = term.value
                    WHERE removed.Id = $memory)
                OR NOT EXISTS (
                    SELECT 1 FROM Messages source WHERE source.Id = MemoryEntries.Evidence
                      AND source.ConversationId = $id AND source.IsEffective = 1 AND source.IsAssistant = 0
                      AND source.Director = 0 AND instr(source.Content, $text) = 0
                      AND instr(source.Content, MemoryEntries.Content) > 0));
            DELETE FROM ConversationSummaries WHERE ConversationId = $id;
            DELETE FROM MemoryCursors WHERE ConversationId = $id;
            """, tx, ("$id", id), ("$memory", memoryId), ("$subject", subject), ("$attribute", attribute),
            ("$text", text), ("$evidence", evidence));
        forget.ExecuteNonQuery();
        TouchRevision(db, tx, id);
        RefreshTitleDraft(db, tx, id);
        tx.Commit();
    }
}
