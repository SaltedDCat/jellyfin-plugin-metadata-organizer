using System.Reflection;
using HarmonyLib;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.LocalMetadata.Images;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using MediaBrowser.Providers.Manager;
using MediaBrowser.XbmcMetadata.Providers;
using MediaBrowser.XbmcMetadata.Savers;

namespace Jellyfin.Plugin.MetadataOrganizer;

[HarmonyPatch(typeof(ProviderManager), "IsSaverEnabledForItem")]
internal static class EnableNfo
{
    static void Postfix(IMetadataSaver saver, BaseItem item, LibraryOptions libraryOptions, ItemUpdateType updateType, ref bool __result)
    {
        if (__result || saver is not BaseNfoSaver || !Layout.Selected(libraryOptions) || !Layout.Eligible(item)) return;
        var hasNfo = File.Exists(Layout.Nfo(item.Path)) || File.Exists(Path.ChangeExtension(item.Path, ".nfo"))
            || (item is Movie && !item.IsInMixedFolder && File.Exists(Path.Combine(item.ContainingFolderPath, "movie.nfo")));
        // A first local-only scan can have no downloaded metadata and a lower update reason.
        __result = saver.IsEnabledFor(item, hasNfo ? updateType : ItemUpdateType.MetadataEdit);
    }
}

[HarmonyPatch]
internal static class NfoWriter
{
    static IEnumerable<MethodBase> TargetMethods() =>
        new[] { typeof(EpisodeNfoSaver), typeof(MovieNfoSaver) }.Select(type => AccessTools.DeclaredMethod(type, "GetLocalSavePath"));

    static void Postfix(BaseItem item, ref string __result)
    {
        if (Layout.Enabled(item))
            __result = Layout.Nfo(item.Path);
    }
}

[HarmonyPatch]
internal static class NfoReader
{
    static IEnumerable<MethodBase> TargetMethods() =>
        new[] { typeof(EpisodeNfoProvider), typeof(MovieNfoProvider).BaseType! }
            .Select(type => AccessTools.DeclaredMethod(type, "GetXmlFile"));

    static void Postfix(ItemInfo info, IDirectoryService directoryService, ref FileSystemMetadata? __result)
    {
        if (!File.Exists(info.Path)) return;
        var organized = directoryService.GetFile(Layout.Nfo(info.Path));
        if (organized is null) return;
        var parent = BaseItem.LibraryManager.GetItemById(info.ParentId);
        if (parent is not null && Layout.CanRead(parent)
            && (__result is null || Layout.Selected(BaseItem.LibraryManager.GetLibraryOptions(parent))))
            __result = organized;
    }
}

[HarmonyPatch(typeof(ImageSaver), "GetSavePaths")]
internal static class JpegWriter
{
    static bool Prefix(BaseItem item, ImageType type, int? imageIndex, string mimeType, ref string[] __result)
    {
        if (type == ImageType.Chapter || !mimeType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) || !Layout.Enabled(item))
            return true;
        __result = [Layout.Image(item, type, imageIndex ?? 0, ".jpg")];
        return false;
    }
}

[HarmonyPatch]
internal static class JpegReader
{
    static IEnumerable<MethodBase> TargetMethods() => new[] { typeof(LocalImageProvider), typeof(EpisodeLocalImageProvider) }
        .Select(type => AccessTools.DeclaredMethod(type, "GetImages", [typeof(BaseItem), typeof(IDirectoryService)]));

    static void Postfix(BaseItem item, IDirectoryService directoryService, ref IEnumerable<LocalImageInfo> __result)
    {
        if (!Layout.Eligible(item) || !Directory.Exists(Layout.Metadata(item.Path)) || !Layout.CanRead(item)) return;

        var images = new List<LocalImageInfo>();
        var files = directoryService.GetFiles(Layout.Metadata(item.Path));
        foreach (var type in Enum.GetValues<ImageType>().Where(type => type != ImageType.Chapter))
        {
            var first = Path.GetFileNameWithoutExtension(Layout.Image(item, type, 0, ".jpg"));
            var matching = files.Where(file => Layout.Jpeg(file.Name))
                .Select(file => (File: file, Index: ImageIndex(Path.GetFileNameWithoutExtension(file.Name), first)))
                .Where(entry => entry.Index >= 0).OrderBy(entry => entry.Index);
            images.AddRange(matching.Select(entry => new LocalImageInfo { Type = type, FileInfo = entry.File }));
        }

        var combined = Layout.Enabled(item) ? images.Concat(__result) : __result.Concat(images);
        __result = combined.DistinctBy(image => image.FileInfo.FullName, Layout.Paths).ToArray();
    }

    private static int ImageIndex(string name, string first)
    {
        if (name.Equals(first, StringComparison.OrdinalIgnoreCase)) return 0;
        return name.StartsWith(first, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(name.AsSpan(first.Length), System.Globalization.NumberStyles.None, null, out var index) && index > 0 ? index : -1;
    }
}
