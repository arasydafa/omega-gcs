using System.Data.SQLite;
using System.IO;
using Omega_Ground_Control_Station.Services;

namespace Gcs.UiTests;

public sealed class MbTilesTests
{
    /// <summary>A file holding one tile at web-map position (x 3, y 1) of zoom 2.</summary>
    internal static string Create(byte[] tile, string format = "png", bool wholeWorld = false)
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mbtiles");
        using var connection = new SQLiteConnection(
            new SQLiteConnectionStringBuilder { DataSource = path, Pooling = false }.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE metadata (name TEXT, value TEXT);" +
            "CREATE TABLE tiles (zoom_level INTEGER, tile_column INTEGER, tile_row INTEGER, tile_data BLOB);" +
            "INSERT INTO metadata VALUES ('name', 'Field'), ('format', @format);" +
            // Row 2 from the south is y 1 from the north at zoom 2.
            "INSERT INTO tiles VALUES (2, 3, 2, @tile);";
        command.Parameters.AddWithValue("@format", format);
        command.Parameters.AddWithValue("@tile", tile);
        command.ExecuteNonQuery();
        if (wholeWorld)
        {
            command.CommandText =
                "DELETE FROM tiles;" +
                "WITH RECURSIVE n(i) AS (SELECT 0 UNION ALL SELECT i + 1 FROM n WHERE i < 3) " +
                "INSERT INTO tiles SELECT 2, a.i, b.i, @tile FROM n a, n b;";
            command.ExecuteNonQuery();
        }

        return path;
    }

    [Fact]
    public void Reads_A_Tile_By_Its_Web_Map_Position()
    {
        byte[] tile = { 1, 2, 3 };
        string path = Create(tile);
        try
        {
            using var file = MbTilesFile.Open(path);
            Assert.Equal(("Field", 2, 2), (file.Info.Name, file.Info.MinZoom, file.Info.MaxZoom));
            Assert.Equal(tile, file.Tile(3, 1, 2));
            Assert.Null(file.Tile(3, 2, 2));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Refuses_Vector_Tiles_And_Files_That_Are_Not_Maps()
    {
        string vector = Create(new byte[] { 1 }, "pbf");
        string junk = Path.GetTempFileName();
        File.WriteAllText(junk, "not a database");
        try
        {
            Assert.Contains("vector", Assert.Throws<IOException>(() => MbTilesFile.Open(vector)).Message);
            Assert.Throws<IOException>(() => MbTilesFile.Open(junk));
            Assert.Throws<IOException>(() => MbTilesFile.Open(junk + ".missing"));
        }
        finally
        {
            File.Delete(vector);
            File.Delete(junk);
        }
    }
}
