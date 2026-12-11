using System.Reflection;
using Emby.Server.Implementations.Library;
using HarmonyLib;
using TrickplayInfo = Jellyfin.Database.Implementations.Entities.TrickplayInfo;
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
        if (libraryOptions.SaveTrickplayWithMedia || !protectExisting) return;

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
    private static readonly SemaphoreSlim StrmDiscovery = new(1, 1);
    private static readonly Func<TrickplayManager, Video, bool, CancellationToken, Task> Discover =
        AccessTools.MethodDelegate<Func<TrickplayManager, Video, bool, CancellationToken, Task>>(
            AccessTools.DeclaredMethod(typeof(TrickplayManager), "DiscoverExistingTrickplayAsync"));

    static bool Prefix(TrickplayManager __instance, Video video, CancellationToken cancellationToken, ref Task __result)
    {
        if (Root.Value is not null || !Layout.Eligible(video) || !Layout.CanRead(video)) return true;
        __result = ReadRoots(__instance, video, cancellationToken);
        return false;
    }

    internal static bool IsStrm(Video video) =>
        string.Equals(Path.GetExtension(video.Path), ".strm", StringComparison.OrdinalIgnoreCase);

    internal static async Task ReadRoots(TrickplayManager manager, Video video, CancellationToken token)
    {
        var paths = new[] { Layout.Trick(video.Path), Layout.OldTrick(video.Path), MigrationTask.InternalTrick(video) };
        var strm = IsStrm(video);
        if (strm) await StrmDiscovery.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Even an empty library should run the native orphan check once.
            await ReadDirectories(manager, video, paths.Where(Directory.Exists).DefaultIfEmpty(paths[0]), token).ConfigureAwait(false);
        }
        finally { if (strm) StrmDiscovery.Release(); }
    }

    internal static async Task<bool> RegisterMissingStrm(TrickplayManager manager, Video video, CancellationToken token)
    {
        if (!Layout.Enabled(video)) return false;
        var paths = new[] { Layout.Trick(video.Path), Layout.OldTrick(video.Path) }.Where(Directory.Exists).ToArray();
        if (paths.Length == 0) return false;

        // Recheck under the same lock as migration: a metadata refresh and a repair can overlap.
        await StrmDiscovery.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if ((await manager.GetTrickplayResolutions(video.Id).ConfigureAwait(false)).Count != 0) return false;
            await ReadDirectories(manager, video, paths, token).ConfigureAwait(false);
            return (await manager.GetTrickplayResolutions(video.Id).ConfigureAwait(false)).Count != 0;
        }
        finally { StrmDiscovery.Release(); }
    }

    private static async Task ReadDirectories(TrickplayManager manager, Video video, IEnumerable<string> paths, CancellationToken token)
    {
        try
        {
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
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

// Jellyfin omits remote media sources from the manifest, including local STRMs with local tiles.
[HarmonyPatch(typeof(TrickplayManager), nameof(TrickplayManager.GetTrickplayManifest))]
internal static class StrmTrickplayManifest
{
    static void Postfix(TrickplayManager __instance, BaseItem item, ref Task<Dictionary<string, Dictionary<int, TrickplayInfo>>> __result)
    {
        if (item is Video video && (TrickplayDiscovery.IsStrm(video) || video.HasLocalAlternateVersions || video.LinkedAlternateVersions.Length > 0))
            __result = IncludeStrmSources(__result, __instance, video);
    }

    private static async Task<Dictionary<string, Dictionary<int, TrickplayInfo>>> IncludeStrmSources(
        Task<Dictionary<string, Dictionary<int, TrickplayInfo>>> original, TrickplayManager manager, Video video)
    {
        var manifest = await original.ConfigureAwait(false);
        if (!video.HasLocalAlternateVersions && video.LinkedAlternateVersions.Length == 0)
        {
            // The common single-source case already has its owning item and source ID.
            var id = video.Id.ToString("N");
            if (video.IsShortcut && !string.IsNullOrEmpty(video.ShortcutPath) && !manifest.ContainsKey(id))
                await AddRegisteredSource(video, id).ConfigureAwait(false);
            return manifest;
        }

        foreach (var source in video.GetMediaSources(false))
        {
            if (!source.IsRemote || manifest.ContainsKey(source.Id) || !Guid.TryParse(source.Id, out var id)) continue;
            var item = id == video.Id ? video : BaseItem.LibraryManager.GetItemById(id) as Video;
            if (item is not null && TrickplayDiscovery.IsStrm(item))
                await AddRegisteredSource(item, source.Id).ConfigureAwait(false);
        }
        return manifest;

        async Task AddRegisteredSource(Video item, string sourceId)
        {
            var widths = await manager.GetTrickplayResolutions(item.Id).ConfigureAwait(false);
            if (widths.Count > 0 && Layout.Eligible(item) && Layout.CanRead(item)) manifest[sourceId] = widths;
        }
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
