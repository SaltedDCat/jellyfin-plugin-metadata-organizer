using System.Text;
using HarmonyLib;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Primitives;

namespace Jellyfin.Plugin.MetadataOrganizer;

// Serve the dashboard enhancement with the bundled web client, using Jellyfin's own
// static-file middleware so BaseUrl, compression and conditional requests still apply.
[HarmonyPatch(typeof(StaticFileExtensions), nameof(StaticFileExtensions.UseStaticFiles),
    [typeof(IApplicationBuilder), typeof(StaticFileOptions)])]
internal static class LibraryEditorWeb
{
    internal const string ScriptName = "metadata-organizer-library.js";

    static void Prefix(StaticFileOptions options)
    {
        if (options.RequestPath == "/web" && options.FileProvider is { } files)
            options.FileProvider = new DashboardFiles(files);
    }

    private sealed class DashboardFiles(IFileProvider original) : IFileProvider
    {
        private readonly Lazy<IFileInfo> _script = new(() =>
        {
            var assembly = typeof(Plugin).Assembly;
            using var stream = assembly.GetManifestResourceStream("MetadataOrganizer.LibraryEditor.js")!;
            using var reader = new StreamReader(stream);
            return new WebFile(ScriptName, reader.ReadToEnd(), File.GetLastWriteTimeUtc(assembly.Location));
        });

        public IFileInfo GetFileInfo(string subpath)
        {
            var name = subpath.TrimStart('/');
            if (name == ScriptName) return _script.Value;
            var file = original.GetFileInfo(subpath);
            if (name != "index.html" || !file.Exists) return file;

            using var reader = new StreamReader(file.CreateReadStream());
            var html = reader.ReadToEnd();
            var end = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            if (end < 0) return file;
            var modified = file.LastModified > _script.Value.LastModified ? file.LastModified : _script.Value.LastModified;
            return new WebFile(name, html.Insert(end, $"<script defer src=\"{ScriptName}?v={typeof(Plugin).Assembly.GetName().Version}\"></script>"), modified);
        }

        public IDirectoryContents GetDirectoryContents(string subpath) => original.GetDirectoryContents(subpath);
        public IChangeToken Watch(string filter) => original.Watch(filter);
    }

    private sealed class WebFile(string name, string content, DateTimeOffset lastModified) : IFileInfo
    {
        private readonly byte[] _bytes = Encoding.UTF8.GetBytes(content);
        public bool Exists => true;
        public long Length => _bytes.Length;
        public string? PhysicalPath => null;
        public string Name => name;
        public DateTimeOffset LastModified => lastModified;
        public bool IsDirectory => false;
        public Stream CreateReadStream() => new MemoryStream(_bytes, writable: false);
    }
}
