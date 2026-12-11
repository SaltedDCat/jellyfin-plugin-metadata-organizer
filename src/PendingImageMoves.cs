using System.Text.Json;
using MediaBrowser.Controller.Entities;

namespace Jellyfin.Plugin.MetadataOrganizer;

// The database may already point to the copy after a restart. Keep enough information to finish cleaning the original.
internal sealed record PendingImageMove(string Source, string Target, string Hash);

internal sealed class PendingImageMoves(BaseItem item)
{
    private readonly string _path = Path.Combine(BaseItem.ConfigurationManager.ApplicationPaths.DataPath, "metadata-organizer", item.Id + ".json");

    public IReadOnlyList<PendingImageMove> Read()
        => File.Exists(_path) ? JsonSerializer.Deserialize<PendingImageMove[]>(File.ReadAllBytes(_path))! : [];

    public void Save(IEnumerable<PendingImageMove> moves)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(moves));
        File.Move(temp, _path, true);
    }

    public void Complete()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }
}
