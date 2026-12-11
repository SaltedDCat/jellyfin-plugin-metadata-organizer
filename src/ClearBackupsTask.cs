using System.Text.RegularExpressions;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Tasks;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MetadataOrganizer;

public sealed partial class ClearBackupsTask(IApplicationPaths paths, ILogger<ClearBackupsTask> log) : IScheduledTask
{
    public string Name => "清理 Jellyfin 备份 ZIP（临时）";
    public string Key => "MetadataOrganizerClearBackupZips";
    public string Category => "Metadata Organizer";
    public string Description => $"手动永久删除 {paths.BackupPath} 直属目录中符合 jellyfin-backup-YYYYMMDDhhmmss.zip 命名的备份。";
    public IEnumerable<TaskTriggerInfo> GetDefaultTriggers() => [];

    [GeneratedRegex(@"\Ajellyfin-backup-[0-9]{14}\.zip\z", RegexOptions.CultureInvariant)]
    private static partial Regex BackupName();

    public Task ExecuteAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var root = new DirectoryInfo(paths.BackupPath);
        cancellationToken.ThrowIfCancellationRequested();
        if (root.LinkTarget is not null)
            throw new IOException($"备份目录为符号链接，已停止清理：{root.FullName}");

        var files = root.Exists ? root.GetFiles() : [];
        var deleted = 0;
        var failed = 0;
        for (var i = 0; i < files.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[i];
            if (BackupName().IsMatch(file.Name) && file.LinkTarget is null)
            {
                try
                {
                    file.Delete();
                    deleted++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    log.LogError(ex, "备份删除失败 {Path}", file.FullName);
                }
            }

            progress.Report(100d * (i + 1) / files.Length);
        }

        log.LogInformation("备份清理完成 {Directory}：删除 {Deleted}，失败 {Failed}", root.FullName, deleted, failed);
        if (failed > 0) throw new IOException($"{failed} 个备份删除失败，详情见 Jellyfin 日志。");
        progress.Report(100);
        return Task.CompletedTask;
    }
}
