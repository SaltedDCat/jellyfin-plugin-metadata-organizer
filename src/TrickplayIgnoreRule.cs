using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Resolvers;
using MediaBrowser.Model.IO;

namespace Jellyfin.Plugin.MetadataOrganizer;

// A visible subdirectory changes 12.1's single-movie folder resolution.
// Ignore only a container of per-video trickplay directories, including after the library switch is turned off.
public sealed class TrickplayIgnoreRule : IResolverIgnoreRule
{
    public bool ShouldIgnore(FileSystemMetadata fileInfo, BaseItem? parent)
    {
        if (!fileInfo.IsDirectory || fileInfo.Name != "trickplay" || parent is null || !Layout.CanRead(parent)) return false;
        var folder = new DirectoryInfo(fileInfo.FullName);
        if (!folder.Exists || folder.LinkTarget is not null) return false;
        var entries = folder.EnumerateFileSystemInfos().ToArray();
        return entries.Length > 0 && entries.All(entry => entry is DirectoryInfo && entry.Name.EndsWith(".trickplay", StringComparison.Ordinal));
    }
}
