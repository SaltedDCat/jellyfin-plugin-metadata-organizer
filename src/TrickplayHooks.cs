using System.Reflection;
using Emby.Server.Implementations.Library;
using HarmonyLib;
using Jellyfin.Server.Implementations.Trickplay;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Configuration;

namespace Jellyfin.Plugin.MetadataOrganizer;

[HarmonyPatch(typeof(TrickplayManager), nameof(TrickplayManager.RefreshTrickplayDataAsync))]
internal static class TrickplayRefresh
{
    private static readonly MethodInfo Clone = AccessTools.Method(typeof(object), "MemberwiseClone");

    static void Prefix(Video video, ref LibraryOptions libraryOptions, bool replace)
    {
        if (!Layout.Eligible(video) || libraryOptions is null) return;
        var protectExisting = !replace && !libraryOptions.EnableTrickplayImageExtraction && Layout.CanRead(video) && Directory.Exists(Layout.Trick(video.Path));
        if (libraryOptions.SaveTrickplayWithMedia || !(Layout.Selected(libraryOptions) || protectExisting)) return;

        // The options object is shared with other items and the dashboard.
        libraryOptions = (LibraryOptions)Clone.Invoke(libraryOptions, null)!;
        libraryOptions.SaveTrickplayWithMedia = true;
    }
}

[HarmonyPatch(typeof(PathManager), nameof(PathManager.GetTrickplayDirectory))]
internal static class TrickplayRoot
{
    static void Postfix(BaseItem item, bool saveWithMedia, ref string __result)
    {
        if (saveWithMedia && TrickplayDiscovery.Root.Value is { } discoveryRoot)
            __result = discoveryRoot;
        else if (saveWithMedia && Layout.Enabled(item))
            __result = Layout.Trick(item.Path);
    }
}

[HarmonyPatch(typeof(PathManager), nameof(PathManager.GetExtractedDataPaths))]
internal static class TrickplayCleanup
{
    static void Postfix(BaseItem item, ref IReadOnlyList<string> __result)
    {
        if (item is Video && item.IsFileProtocol && !string.IsNullOrEmpty(item.Path) && Layout.CanRead(item))
            __result = __result.Append(Layout.OldTrick(item.Path)).Append(Layout.Trick(item.Path)).Distinct(Layout.Paths).ToArray();
    }
}

[HarmonyPatch(typeof(TrickplayManager), "DiscoverExistingTrickplayAsync")]
internal static class TrickplayDiscovery
{
    internal static readonly AsyncLocal<string?> Root = new();
    private static readonly Func<TrickplayManager, Video, bool, CancellationToken, Task> Discover =
        AccessTools.MethodDelegate<Func<TrickplayManager, Video, bool, CancellationToken, Task>>(
            AccessTools.DeclaredMethod(typeof(TrickplayManager), "DiscoverExistingTrickplayAsync"));

    static bool Prefix(TrickplayManager __instance, Video video, CancellationToken cancellationToken, ref Task __result)
    {
        if (Root.Value is not null || !Layout.Eligible(video) || !Layout.CanRead(video)) return true;
        __result = ReadRoots(__instance, video, cancellationToken);
        return false;
    }

    internal static async Task ReadRoots(TrickplayManager manager, Video video, CancellationToken token)
    {
        try
        {
            var paths = new[] { Layout.Trick(video.Path), Layout.OldTrick(video.Path), MigrationTask.InternalTrick(video) };
            // Even an empty library should run the native orphan check once.
            foreach (var path in paths.Where(Directory.Exists).DefaultIfEmpty(paths[0]))
            {
                Root.Value = path;
                await Discover(manager, video, true, token).ConfigureAwait(false);
            }
        }
        finally { Root.Value = null; }
    }
}

[HarmonyPatch(typeof(TrickplayManager), nameof(TrickplayManager.GetTrickplayDirectory))]
internal static class DiscoverResolution
{
    static void Postfix(BaseItem item, bool saveWithMedia, ref string __result)
    {
        if (TrickplayDiscovery.Root.Value is null || !saveWithMedia || !Layout.Eligible(item)) return;
        var leaf = Path.GetFileName(__result);
        var candidates = new[] { __result, Path.Combine(Layout.Trick(item.Path), leaf), Path.Combine(Layout.OldTrick(item.Path), leaf), Path.Combine(MigrationTask.InternalTrick(item), leaf) };
        __result = candidates.FirstOrDefault(path => Directory.Exists(path) && Directory.EnumerateFiles(path, "*.jpg").Any()) ?? __result;
    }
}

[HarmonyPatch(typeof(TrickplayManager), nameof(TrickplayManager.GetTrickplayTilePathAsync))]
internal static class TrickplayPlayback
{
    static void Postfix(BaseItem item, bool saveWithMedia, ref Task<string> __result)
    {
        if (Layout.Eligible(item) && Layout.CanRead(item))
            __result = Resolve(__result, item, saveWithMedia);
    }

    private static async Task<string> Resolve(Task<string> original, BaseItem item, bool saveWithMedia)
    {
        var path = await original.ConfigureAwait(false);
        if (string.IsNullOrEmpty(path)) return path;
        var leaf = Path.Combine(Path.GetFileName(Path.GetDirectoryName(path))!, Path.GetFileName(path));
        var organized = Path.Combine(Layout.Trick(item.Path), leaf);
        if (Layout.Enabled(item) && File.Exists(organized)) return organized;
        if (File.Exists(path)) return path;
        var legacy = Path.Combine(Layout.OldTrick(item.Path), leaf);
        if (File.Exists(legacy)) return legacy;
        if (File.Exists(organized)) return organized;
        return saveWithMedia ? Path.Combine(MigrationTask.InternalTrick(item), leaf) : path;
    }
}

[HarmonyPatch(typeof(TrickplayManager), nameof(TrickplayManager.MoveGeneratedTrickplayDataAsync))]
internal static class NativeMigration
{
    static bool Prefix(Video video, ref Task __result)
    {
        if (!Layout.Enabled(video)) return true;
        // The organizer task verifies both originals and destinations, including when both already exist.
        __result = Task.CompletedTask;
        return false;
    }
}
