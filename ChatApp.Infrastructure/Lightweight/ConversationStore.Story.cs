using ChatApp.Core.Lightweight;

namespace ChatApp.Infrastructure.Lightweight;

public sealed partial class ConversationStore
{
    public StoryProfile ReadStoryProfile(int id)
    {
        using var db = Open();
        using var query = Command(db, "SELECT UserCharacter, Setting FROM StoryProfiles WHERE ConversationId = $id", null, ("$id", id));
        using var reader = query.ExecuteReader();
        return reader.Read() ? new(reader.GetString(0), reader.GetString(1)) : new("", "");
    }

    public void SaveStoryProfile(int id, StoryProfile profile)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = Command(db, """
            INSERT INTO StoryProfiles VALUES ($id, $user, $setting)
            ON CONFLICT(ConversationId) DO UPDATE SET UserCharacter = excluded.UserCharacter, Setting = excluded.Setting
            """, tx, ("$id", id), ("$user", profile.UserCharacter.Trim()), ("$setting", profile.Setting.Trim()));
        command.ExecuteNonQuery();
        TouchRevision(db, tx, id);
        tx.Commit();
    }

    public IReadOnlyList<StoryCharacter> ListCharacters(int id)
    {
        using var db = Open();
        using var query = Command(db, """
            SELECT Name, Notes, BlockReturn, SourceUrl FROM ConversationCharacters
            WHERE ConversationId = $id ORDER BY Name
            """, null, ("$id", id));
        using var reader = query.ExecuteReader();
        var characters = new List<StoryCharacter>();
        while (reader.Read())
            characters.Add(new(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2), reader.GetString(3)));
        return characters;
    }

    public void SaveCharacter(int id, StoryCharacter character)
    {
        var name = character.Name.Trim();
        if (name.Length is < 1 or > 100)
            throw new InvalidOperationException("请输入角色名。");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = Command(db, """
            INSERT INTO ConversationCharacters VALUES ($id, $name, $notes, $blocked, $source)
            ON CONFLICT(ConversationId, Name) DO UPDATE
            SET Notes = excluded.Notes, BlockReturn = excluded.BlockReturn, SourceUrl = excluded.SourceUrl
            """, tx, ("$id", id), ("$name", name), ("$notes", character.Notes.Trim()),
            ("$blocked", character.BlockReturn), ("$source", character.SourceUrl));
        command.ExecuteNonQuery();
        TouchRevision(db, tx, id);
        tx.Commit();
    }

    public void RemoveCharacter(int id, string name)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = Command(db, "DELETE FROM ConversationCharacters WHERE ConversationId = $id AND Name = $name",
            tx, ("$id", id), ("$name", name));
        if (command.ExecuteNonQuery() > 0)
            TouchRevision(db, tx, id);
        tx.Commit();
    }
}
