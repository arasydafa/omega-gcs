using System.Data.SQLite;
using System.IO;
using Gcs.Core.Navigation;

namespace Omega_Ground_Control_Station.Services;

/// <summary>A raster MBTiles file the operator brought, opened read-only.</summary>
public sealed class MbTilesFile : IDisposable
{
    private readonly object _gate = new();
    private readonly SQLiteConnection _connection;
    private bool _disposed;

    private MbTilesFile(SQLiteConnection connection, MbTilesInfo info)
    {
        _connection = connection;
        Info = info;
    }

    public MbTilesInfo Info { get; }

    /// <exception cref="IOException">The file is missing, not an MBTiles file, or holds vector tiles.</exception>
    public static MbTilesFile Open(string path)
    {
        if (!File.Exists(path))
            throw new IOException("The offline map file was not found.");

        SQLiteConnection? connection = null;
        try
        {
            var builder = new SQLiteConnectionStringBuilder { DataSource = path, ReadOnly = true, Pooling = false };
            connection = new SQLiteConnection(builder.ConnectionString);
            connection.Open();

            var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var command = new SQLiteCommand("SELECT name, value FROM metadata", connection))
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                    metadata[reader.GetValue(0).ToString() ?? string.Empty] = reader.GetValue(1).ToString() ?? string.Empty;
            }

            (int, int) zooms;
            using (var command = new SQLiteCommand("SELECT MIN(zoom_level), MAX(zoom_level) FROM tiles", connection))
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read() || reader.IsDBNull(0))
                    throw new IOException("The offline map file holds no tiles.");
                zooms = (Convert.ToInt32(reader.GetValue(0)), Convert.ToInt32(reader.GetValue(1)));
            }

            var file = new MbTilesFile(connection, MbTilesInfo.From(metadata, zooms));
            connection = null;
            return file;
        }
        catch (InvalidDataException ex)
        {
            throw new IOException(ex.Message);
        }
        catch (SQLiteException)
        {
            throw new IOException("This is not a readable MBTiles file.");
        }
        finally
        {
            connection?.Dispose();
        }
    }

    /// <summary>The tile at web-map coordinates, or null when the file does not cover it.</summary>
    public byte[]? Tile(long x, long y, int zoom)
    {
        // Tile threads arrive together; one connection serves them in turn.
        lock (_gate)
        {
            if (_disposed)
                return null;

            using var command = new SQLiteCommand(
                "SELECT tile_data FROM tiles WHERE zoom_level = @z AND tile_column = @x AND tile_row = @y",
                _connection);
            command.Parameters.AddWithValue("@z", zoom);
            command.Parameters.AddWithValue("@x", x);
            command.Parameters.AddWithValue("@y", MbTilesInfo.FlipRow(y, zoom));
            return command.ExecuteScalar() as byte[];
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _connection.Dispose();
        }
    }
}
