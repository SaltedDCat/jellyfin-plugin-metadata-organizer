using HarmonyLib;
using Jellyfin.Data.Enums;
using Jellyfin.Server.Implementations.Trickplay;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Trickplay;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataOrganizer;

// Reuse the duration, when available, from the completed metadata refresh.
[HarmonyPatch(typeof(BaseItem), nameof(BaseItem.RefreshMetadata), [typeof(MetadataRefreshOptions), typeof(CancellationToken)])]
internal static class StrmTrickplayImport
{
    static void Postfix(BaseItem __instance, CancellationToken cancellationToken, ref Task<ItemUpdateType> __result)
    {
        if (__instance is Video video && TrickplayDiscovery.IsStrm(video) && Plugin.Instance?.Trickplay is TrickplayManager manager)
            __result = RegisterAfterRefresh(__result, manager, video, cancellationToken);
    }

    private static async Task<ItemUpdateType> RegisterAfterRefresh(Task<ItemUpdateType> refresh, TrickplayManager manager, Video video, CancellationToken token)
    {
        var result = await refresh.ConfigureAwait(false);
        try
        {
            await TrickplayDiscovery.RegisterMissingStrm(manager, video, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            BaseItem.Logger.LogWarning(ex, "STRM 入库时补登记 Trickplay 失败 {Path}", video.Path);
        }
        return result;
    }
}

public sealed class StrmTrickplayTask(ILibraryManager library, ITrickplayManager trickplay, ILogger<StrmTrickplayTask> log) : IScheduledTask
{
    public string Name => "补登记 STRM 进度条预览图";
    public string Key => "MetadataOrganizerRepairStrmTrickplay";
    public string Description => "检查已启用子目录存储的媒体库，将已有的同名预览图登记到缺少 Trickplay 索引的 STRM 条目。";
    public string Category => "Metadata Organizer";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() =>
        [new TaskTriggerInfo { Type = TaskTriggerInfoType.DailyTrigger, TimeOfDayTicks = TimeSpan.FromHours(4).Ticks }];

    public async Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var manager = (TrickplayManager)trickplay;
        var query = new InternalItemsQuery
        {
            Recursive = true,
            MediaTypes = [MediaType.Video],
            IncludeAlternateVersions = true,
            IncludeOwnedItems = true,
            GroupByPresentationUniqueKey = false,
            Limit = 256
        };
        var registered = 0;
        var failed = 0;
        var offset = 0;
        var total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            query.StartIndex = offset;
            var page = library.QueryItems(query);
            if (offset == 0)
            {
                total = page.TotalRecordCount;
                query.EnableTotalRecordCount = false;
            }
            foreach (var item in page.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item is not Video video || !TrickplayDiscovery.IsStrm(video)) continue;
                try
                {
                    if (await TrickplayDiscovery.RegisterMissingStrm(manager, video, cancellationToken).ConfigureAwait(false))
                        registered++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    log.LogWarning(ex, "STRM Trickplay 补登记失败 {Path}", video.Path);
                }
            }
            offset += page.Items.Count;
            if (page.Items.Count < query.Limit) break;
            progress.Report(100d * offset / Math.Max(offset, total));
        }
        progress.Report(100);
        log.LogInformation("STRM Trickplay 补登记完成：已补登记 {Registered}，失败 {Failed}", registered, failed);
        if (failed > 0) throw new IOException($"{failed} 个 STRM 条目补登记失败，详情见 Jellyfin 日志。");
    }
}
