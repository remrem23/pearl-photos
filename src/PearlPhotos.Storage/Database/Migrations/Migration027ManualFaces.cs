using Microsoft.Data.Sqlite;

namespace PearlPhotos.Storage;

/// <summary>
/// Schema v27 (T207): faces the person marked by hand ("Mark a face": a profile, a face in shadow, a small one Pearl did
/// not find). <c>faces.manual = 1</c>: the person's decision, as an answer is: a rescan keeps the face (a face Pearl finds
/// in its place is the same face and is not added again), a rebuild keeps it with its person (its "yes" is in
/// <c>face_answers</c>). Additive: one column with a default; existing faces are Pearl's (0). A backup of the catalog is
/// made before, as for every migration.
/// </summary>
public sealed class Migration027ManualFaces : IDatabaseMigration
{
    public int Version => 27;

    public string Name => "Faces marked by hand";

    public async Task ApplyAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken = default)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        // Once only, whatever the catalog went through (a column cannot be added twice).
        command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('faces') WHERE name = 'manual';";
        if (Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) > 0)
        {
            return;
        }

        command.CommandText = "ALTER TABLE faces ADD COLUMN manual INTEGER NOT NULL DEFAULT 0;";
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
