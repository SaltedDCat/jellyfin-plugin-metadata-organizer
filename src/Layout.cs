using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.MetadataOrganizer;

internal static class Layout
{
    public const string Option = "使用子目录存储媒体文件metadata"; // Persisted in LibraryOptions.MetadataSavers.
    public static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    public static bool HasMarker(LibraryOptions options) => options.MetadataSavers?.Contains(Option) == true;
    public static bool Selected(LibraryOptions? options) =>
        options is { SaveLocalMetadata: true, SaveTrickplayWithMedia: true } && HasMarker(options);
    public static bool Eligible(BaseItem item) => item is Video && item.IsFileProtocol && !item.IsFolder && File.Exists(item.Path);
    public static bool Enabled(BaseItem item) => Eligible(item) && Selected(BaseItem.LibraryManager.GetLibraryOptions(item));
    public static bool CanRead(BaseItem item)
    {
        var folder = item as CollectionFolder ?? BaseItem.LibraryManager.GetCollectionFolders(item).OfType<CollectionFolder>().FirstOrDefault();
        return folder is not null && (HasMarker(folder.GetLibraryOptions()) || Plugin.Instance?.Configuration.PreviouslyEnabled.Contains(folder.Id) == true);
    }

    public static string Stem(string path) => Path.GetFileNameWithoutExtension(path);
    public static string Metadata(string path) => Path.Combine(Path.GetDirectoryName(path)!, "metadata");
    public static string Nfo(string path) => Path.Combine(Metadata(path), Stem(path) + ".nfo");
    public static string OldTrick(string path) => Path.ChangeExtension(path, ".trickplay");
    public static string Trick(string path) => Path.Combine(Path.GetDirectoryName(path)!, "trickplay", Stem(path) + ".trickplay");
    public static bool Jpeg(string path) => Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg";

    public static string Image(BaseItem item, ImageType type, int index, string extension)
    {
        var kind = type switch
        {
            ImageType.Primary => item is Episode ? "thumb" : "poster",
            ImageType.Thumb => item is Episode ? "landscape" : "thumb",
            ImageType.Backdrop => "fanart",
            _ => type.ToString().ToLowerInvariant()
        };
        return Path.Combine(Metadata(item.Path), $"{Stem(item.Path)}-{kind}{(index == 0 ? "" : index.ToString(System.Globalization.CultureInfo.InvariantCulture))}{extension}");
    }
}
