using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Configuration;
using MediaBrowser.Model.Plugins;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using HarmonyLib;
using Jellyfin.Api.Models.LibraryDtos;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Jellyfin.Server.Implementations.Trickplay;
using MediaBrowser.Model.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Jellyfin.Plugin.MetadataOrganizer;

public sealed class OrganizerConfiguration : BasePluginConfiguration
{
    public Guid[] PreviouslyEnabled { get; set; } = [];
}

public sealed class Plugin : BasePlugin<OrganizerConfiguration>
{
    internal static Plugin? Instance { get; private set; }
    internal TrickplayManager Trickplay { get; }
    private readonly object _configLock = new();

    public Plugin(IApplicationPaths paths, IXmlSerializer xml, TrickplayManager trickplay) : base(paths, xml)
    {
        // The CLR stores four assembly-version components. Use the release version for
        // Jellyfin's installed-plugin API and versioned actions, matching the manifest.
        var release = typeof(Plugin).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (Version.TryParse(release?.Split('+')[0], out var version))
            SetAttributes(AssemblyFilePath, DataFolderPath, version);
        Trickplay = trickplay;
        Instance = this;
    }

    internal void Remember(Guid library)
    {
        lock (_configLock)
        {
            if (Configuration.PreviouslyEnabled.Contains(library)) return;
            Configuration.PreviouslyEnabled = [.. Configuration.PreviouslyEnabled, library];
            SaveConfiguration();
        }
    }

    public override Guid Id => new("d0a9e255-68a2-4a55-9857-e41b7fc7fc18");
    public override string Name => "Metadata Organizer";
    public override string Description => "按媒体库将视频的图片、NFO 和 Trickplay 存入子目录。";
}

public sealed class Registration : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        var version = host.ApplicationVersion;
        if (version.Major != 12 || version.Minor != 1)
            throw new NotSupportedException($"Metadata Organizer requires Jellyfin Server 12.1. Found {version}.");

        // Harmony emits process-lifetime IL helpers. The server loads ordinary plugins in a collectible context.
        var dependency = Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!, "runtime", "0Harmony.dll");
        AssemblyLoadContext.Default.LoadFromAssemblyPath(dependency);
        // Discovery needs the native database-backed manager even when a playback plugin
        // decorates ITrickplayManager and synthesizes resolutions from sidecars.
        services.TryAddSingleton<TrickplayManager>();
        InstallHooks();
        services.Configure<MvcOptions>(options => options.Filters.Add(new LibraryOptionFilter()));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InstallHooks()
    {
        var harmony = new Harmony("org.jellyfin.plugin.metadata-organizer");
        try
        {
            harmony.PatchAll(typeof(Plugin).Assembly);
        }
        catch
        {
            harmony.UnpatchAll(harmony.Id);
            throw;
        }
    }
}

internal sealed class LibraryOptionFilter : IResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (context.Result is ObjectResult { Value: LibraryOptionsResultDto options })
            options.MetadataSavers = [.. options.MetadataSavers, new LibraryOptionInfoDto { Name = Layout.Option, DefaultEnabled = false }];
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}

[HarmonyPatch(typeof(CollectionFolder), nameof(CollectionFolder.SaveLibraryOptions))]
internal static class ValidateLibraryOptions
{
    static void Prefix(string path, LibraryOptions options)
    {
        if (Layout.Selected(options)) return;

        // Legacy libraries may have organized files even when the native flags were off.
        // Remember them before clearing the marker so their files remain discoverable.
        if (Layout.HasMarker(CollectionFolder.GetLibraryOptions(path)))
        {
            var folder = BaseItem.LibraryManager.GetUserRootFolder().Children
                .OfType<CollectionFolder>().FirstOrDefault(folder => Layout.Paths.Equals(folder.Path, path));
            if (folder is not null) Plugin.Instance?.Remember(folder.Id);
        }

        if (Layout.HasMarker(options))
            options.MetadataSavers = options.MetadataSavers!.Where(name => name != Layout.Option).ToArray();
    }
}
