using System.Security.Cryptography;
using Jellyfin.Server.Implementations.Trickplay;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataOrganizer;

public sealed class MigrationTask(ILibraryManager library, IProviderManager providers, ITrickplayManager trickplay, ILogger<MigrationTask> log) : IScheduledTask
{
    public string Name => "迁移媒体文件元数据到子目录";
    public string Key => "MetadataOrganizerMigrate";
    public string Description => "整理已启用媒体库中的视频 JPG、NFO 和 Trickplay。冲突保留两份并记录路径。";
    public string Category => "Metadata Organizer";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [];

    internal static string InternalTrick(BaseItem item)
    {
        var id = item.Id.ToString("D");
        return Path.Combine(BaseItem.ConfigurationManager.ApplicationPaths.TrickplayPath, id[..2], id);
    }

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken token)
    {
        // Build an ownership index across libraries: a season or a disabled library can reference the same JPG.
        var references = new Dictionary<string, HashSet<Guid>>(Layout.Paths);
        var videos = new List<Video>();
        var total = library.GetCount(new InternalItemsQuery { Recursive = true });
        for (int offset = 0; offset < total; offset += 256)
        {
            token.ThrowIfCancellationRequested();
            var page = library.GetItemList(new InternalItemsQuery { Recursive = true, StartIndex = offset, Limit = 256 });
            foreach (var item in page)
            {
                foreach (var image in item.ImageInfos.Where(i => i.IsLocalFile && Layout.Jpeg(i.Path)))
                {
                    if (!references.TryGetValue(image.Path, out var owners)) references[image.Path] = owners = [];
                    owners.Add(item.Id);
                }
                if (item is Video video && Layout.Enabled(video)) videos.Add(video);
            }
        }

        var changed = 0;
        var skipped = 0;
        var conflicts = 0;
        var failed = 0;
        var duplicateStems = videos.GroupBy(v => Path.ChangeExtension(v.Path, null), Layout.Paths)
            .Where(g => g.Select(v => v.Path).Distinct(Layout.Paths).Skip(1).Any()).Select(g => g.Key).ToHashSet(Layout.Paths);
        for (var i = 0; i < videos.Count; i++)
        {
            var video = videos[i];
            token.ThrowIfCancellationRequested();
            try
            {
                if (duplicateStems.Contains(Path.ChangeExtension(video.Path, null))) throw new DestinationConflict(video.Path);
                if (Layout.Enabled(video) && await Migrate(video, references, token)) changed++; else skipped++;
            }
            catch (DestinationConflict ex) { conflicts++; log.LogWarning(ex, "元数据迁移冲突 {Media}", video.Path); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { failed++; log.LogError(ex, "元数据迁移失败 {Media}", video.Path); }
            progress.Report(100d * (i + 1) / videos.Count);
        }
        progress.Report(100);
        log.LogInformation("媒体元数据迁移完成：已迁移 {Changed}，跳过 {Skipped}，冲突 {Conflicts}，失败 {Failed}", changed, skipped, conflicts, failed);
        if (failed > 0) throw new IOException($"{failed} 个视频迁移失败，详情见 Jellyfin 日志。");
    }

    private async Task<bool> Migrate(Video video, Dictionary<string, HashSet<Guid>> references, CancellationToken token)
    {
        var folder = Path.GetDirectoryName(video.Path)!;
        var moves = new Dictionary<string, string>(Layout.Paths);
        var removable = new Dictionary<string, byte[]>(Layout.Paths);
        var published = new Dictionary<string, (string Target, byte[] Hash)>(Layout.Paths);
        var journal = new PendingImageMoves(video);
        var pending = journal.Read();
        foreach (var entry in pending)
        {
            if (!File.Exists(entry.Source)) continue;
            if (!video.ImageInfos.Any(image => Layout.Paths.Equals(image.Path, entry.Target))) continue;
            if (!File.Exists(entry.Target) || Convert.ToHexString(await MigrationFiles.Hash(entry.Target, token)) != entry.Hash)
                throw new DestinationConflict(entry.Target);
            moves[entry.Source] = entry.Target;
        }
        var imageUpdates = new List<(ItemImageInfo Image, string Source, string Target)>();
        bool IsShared(string path) => references.TryGetValue(path, out var owners) && owners.Any(id => id != video.Id);
        foreach (var image in video.ImageInfos)
        {
            if (!image.IsLocalFile || image.Type == ImageType.Chapter || !Layout.Jpeg(image.Path) || !File.Exists(image.Path)) continue;
            var sourceDir = Path.GetDirectoryName(image.Path)!;
            var libraryImages = Path.Combine(BaseItem.ConfigurationManager.ApplicationPaths.InternalMetadataPath, "library");
            var relative = Path.GetRelativePath(libraryImages, sourceDir);
            var inLibraryStorage = !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            if (!inLibraryStorage && !Layout.Paths.Equals(sourceDir, folder)
                && !Layout.Paths.Equals(sourceDir, Path.Combine(folder, "extrafanart"))
                && !Layout.Paths.Equals(sourceDir, Path.Combine(folder, "extrathumbs"))) continue;
            if (Layout.Paths.Equals(sourceDir, folder) && (video is Episode || video.IsInMixedFolder))
            {
                // Generic poster.jpg and season artwork can belong to a directory even before that owner has been scanned.
                var name = Path.GetFileNameWithoutExtension(image.Path);
                var mediaName = Layout.Stem(video.Path);
                if (!name.Equals(mediaName, StringComparison.OrdinalIgnoreCase) && !name.StartsWith(mediaName + "-", StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            var target = Layout.Image(video, image.Type, video.GetImageIndex(image), Path.GetExtension(image.Path));
            if (moves.TryGetValue(image.Path, out var otherTarget) && !Layout.Paths.Equals(otherTarget, target))
                throw new DestinationConflict(image.Path);
            moves[image.Path] = target;
            imageUpdates.Add((image, image.Path, target));
        }

        // Cover file-named episode sidecars even when another image is currently registered.
        var stem = Layout.Stem(video.Path);
        foreach (var sidecar in Directory.EnumerateFiles(folder).Where(Layout.Jpeg))
        {
            if (moves.ContainsKey(sidecar) || IsShared(sidecar)) continue;
            var name = Path.GetFileNameWithoutExtension(sidecar);
            var thumb = name.Equals(stem + "-thumb", StringComparison.OrdinalIgnoreCase);
            if (thumb || name.Equals(stem, StringComparison.OrdinalIgnoreCase) || name.Equals(stem + "-poster", StringComparison.OrdinalIgnoreCase))
            {
                var type = thumb && video is not Episode ? ImageType.Thumb : ImageType.Primary;
                moves[sidecar] = Layout.Image(video, type, 0, Path.GetExtension(sidecar));
            }
        }

        foreach (var (source, target) in moves)
        {
            var hash = await MigrationFiles.Copy(source, target, token);
            published[source] = (target, hash);
            if (!IsShared(source)) removable[source] = hash;
        }

        var changed = moves.Count > 0;
        var nfo = Layout.Nfo(video.Path);
        var sameName = Path.ChangeExtension(video.Path, ".nfo");
        var candidates = new List<string>();
        if (Path.GetFileName(sameName).ToLowerInvariant() is not ("season.nfo" or "tvshow.nfo" or "collection.nfo"))
            candidates.Add(sameName);
        if (video is Movie && !video.IsInMixedFolder) candidates.Add(Path.Combine(folder, "movie.nfo"));
        var sources = candidates.Distinct(Layout.Paths).Where(File.Exists).ToArray();
        foreach (var source in sources)
        {
            var original = await File.ReadAllBytesAsync(source, token);
            var replacement = MigrationFiles.RebaseNfo(original, source, nfo, moves);
            var originalHash = SHA256.HashData(original);
            var sourceHash = await MigrationFiles.Copy(source, nfo, token, replacement);
            if (!originalHash.SequenceEqual(sourceHash)) throw new DestinationConflict(source);
            removable[source] = originalHash;
            published[source] = (nfo, SHA256.HashData(replacement ?? original));
            changed = true;
        }

        if (sources.Length == 0 && File.Exists(nfo) && moves.Count > 0)
        {
            var original = await File.ReadAllBytesAsync(nfo, token);
            var replacement = MigrationFiles.RebaseNfo(original, nfo, nfo, moves);
            if (replacement is not null)
            {
                MigrationFiles.CheckPath(nfo);
                var temp = MigrationFiles.TemporaryPath(nfo);
                try
                {
                    await File.WriteAllBytesAsync(temp, replacement, token);
                    if (!Enumerable.SequenceEqual(original, await File.ReadAllBytesAsync(nfo, token))) throw new DestinationConflict(nfo);
                    File.Move(temp, nfo, true);
                }
                finally { File.Delete(temp); }
            }
        }
        if (imageUpdates.Count > 0)
        {
            var cleanup = moves.Where(pair => removable.ContainsKey(pair.Key))
                .Select(pair => new PendingImageMove(pair.Key, pair.Value, Convert.ToHexString(removable[pair.Key])));
            journal.Save(cleanup);
            foreach (var update in imageUpdates) update.Image.Path = update.Target;
            try { await library.UpdateItemAsync(video, video.GetParent(), ItemUpdateType.None, token); }
            catch { foreach (var update in imageUpdates) update.Image.Path = update.Source; throw; }
        }
        if (!video.ExtraType.HasValue && !File.Exists(nfo))
        {
            await providers.SaveMetadataAsync(video, ItemUpdateType.MetadataEdit, ["Nfo"]);
            if (!File.Exists(nfo)) throw new IOException($"NFO 导出失败：{nfo}");
            changed = true;
        }
        foreach (var (source, hash) in removable)
        {
            var copy = published[source];
            if (!Enumerable.SequenceEqual(copy.Hash, await MigrationFiles.Hash(copy.Target, token))) throw new DestinationConflict(copy.Target);
            await MigrationFiles.RemoveVerified(source, hash, token);
        }
        journal.Complete();

        foreach (var root in new[] { Layout.OldTrick(video.Path), InternalTrick(video) })
            changed |= await MoveTrickplay(root, Layout.Trick(video.Path), token);
        if (trickplay is TrickplayManager manager && Directory.Exists(Layout.Trick(video.Path)))
            await TrickplayDiscovery.ReadRoots(manager, video, token);
        return changed;
    }

    private static async Task<bool> MoveTrickplay(string source, string target, CancellationToken token)
    {
        if (!Directory.Exists(source)) return false;
        MigrationFiles.CheckPath(source);
        var changed = false;
        foreach (var resolution in Directory.GetDirectories(source))
        {
            MigrationFiles.CheckPath(resolution);
            var leaf = Path.GetFileName(resolution);
            if (!System.Text.RegularExpressions.Regex.IsMatch(leaf, @"^\d+ - \d+x\d+$")) continue;
            var destination = Path.Combine(target, leaf);
            MigrationFiles.CheckPath(destination);
            var files = Directory.GetFileSystemEntries(resolution);
            if (files.Length == 0 || files.Any(path => !File.Exists(path) || !Layout.Jpeg(path) || !int.TryParse(Path.GetFileNameWithoutExtension(path), out _)))
                continue;
            var hashes = new Dictionary<string, byte[]>(Layout.Paths);
            Directory.CreateDirectory(target);
            var staging = Path.Combine(target, "." + Guid.NewGuid().ToString("N") + ".tmp");
            var preparing = !Directory.Exists(destination);
            try
            {
                foreach (var file in files)
                {
                    var published = Path.Combine(destination, Path.GetFileName(file));
                    if (!preparing && !File.Exists(published)) throw new DestinationConflict(destination);
                    var copy = preparing ? Path.Combine(staging, Path.GetFileName(file)) : published;
                    hashes[file] = await MigrationFiles.Copy(file, copy, token);
                }
                token.ThrowIfCancellationRequested();
                if (preparing) Directory.Move(staging, destination);
                // A resolution becomes visible as a whole. Cancellation can resume from the complete copy.
                foreach (var (file, hash) in hashes)
                    await MigrationFiles.RemoveVerified(file, hash, token);
                changed = true;
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
            if (!Directory.EnumerateFileSystemEntries(resolution).Any()) Directory.Delete(resolution);
        }
        if (!Directory.EnumerateFileSystemEntries(source).Any()) Directory.Delete(source);
        return changed;
    }
}
