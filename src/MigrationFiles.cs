using System.Security.Cryptography;
using System.Xml.Linq;

namespace Jellyfin.Plugin.MetadataOrganizer;

internal sealed class DestinationConflict(string path) : IOException($"目标内容不同，保留来源和目标：{path}");

internal static class MigrationFiles
{
    internal static async Task<byte[]> Hash(string path, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        return await SHA256.HashDataAsync(file, token);
    }

    internal static void CheckPath(string path)
    {
        for (FileSystemInfo? part = new FileInfo(path); part != null; part = Directory.GetParent(part.FullName))
        {
            if (part.LinkTarget is not null)
                throw new IOException($"迁移路径包含符号链接：{part.FullName}");
        }
    }

    internal static string TemporaryPath(string target) =>
        Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.tmp");

    // Publish a complete file without replacing anything, including a destination created concurrently.
    internal static async Task<byte[]> Copy(string source, string target, CancellationToken token)
    {
        CheckPath(source);
        CheckPath(target);
        var sourceHash = await Hash(source, token);
        if (!File.Exists(target))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = TemporaryPath(target);
            try
            {
                {
                    await using var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    using var input = File.OpenRead(source);
                    await input.CopyToAsync(output, token);
                }
                if (!Enumerable.SequenceEqual(sourceHash, await Hash(temp, token))) throw new IOException($"复制校验失败：{source}");
                try { File.Move(temp, target); }
                catch (IOException) when (File.Exists(target)) { }
            }
            finally { File.Delete(temp); }
        }
        if (!Enumerable.SequenceEqual(sourceHash, await Hash(target, token))) throw new DestinationConflict(target);
        return sourceHash;
    }

    internal static async Task<bool> PublishNfo(string source, byte[] original, string target, byte[] contents, CancellationToken token)
    {
        CheckPath(source);
        CheckPath(target);
        var wanted = SHA256.HashData(contents);
        if (File.Exists(target) && Enumerable.SequenceEqual(wanted, await Hash(target, token))) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temp = TemporaryPath(target);
        try
        {
            await File.WriteAllBytesAsync(temp, contents, token);
            if (!Enumerable.SequenceEqual(wanted, await Hash(temp, token))) throw new IOException($"复制校验失败：{source}");
            if (!Enumerable.SequenceEqual(SHA256.HashData(original), await Hash(source, token))) throw new DestinationConflict(source);
            token.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: true);
            return true;
        }
        finally { File.Delete(temp); }
    }

    internal static async Task RemoveVerified(string path, byte[] expected, CancellationToken token)
    {
        if (!File.Exists(path)) return;
        CheckPath(path);
        if (!Enumerable.SequenceEqual(expected, await Hash(path, token))) throw new DestinationConflict(path);
        File.Delete(path);
    }

    internal static byte[]? RebaseNfo(byte[] contents, string source, string target, Dictionary<string, string> images)
    {
        using var input = new MemoryStream(contents);
        var doc = XDocument.Load(input, LoadOptions.PreserveWhitespace);
        var changed = false;
        string Rebase(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || !Layout.Jpeg(value)
                || Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile) return value;
            var original = Path.GetFullPath(value, Path.GetDirectoryName(source)!);
            var mapped = images.GetValueOrDefault(original, original);
            if (mapped == original && !File.Exists(original)) return value;
            return Path.IsPathFullyQualified(value) ? mapped : Path.GetRelativePath(Path.GetDirectoryName(target)!, mapped);
        }
        foreach (var node in doc.Descendants().Where(e => !e.HasElements &&
            (e.Name.LocalName is "thumb" or "poster" or "fanart" or "landscape" or "banner" || e.Parent?.Name.LocalName == "art")))
        {
            var value = Rebase(node.Value);
            if (value != node.Value) { node.Value = value; changed = true; }
        }
        if (!changed) return null;
        using var buffer = new MemoryStream();
        doc.Save(buffer, SaveOptions.DisableFormatting);
        return buffer.ToArray();
    }
}
