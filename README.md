# Jellyfin Plugin Metadata Organizer

为 **Jellyfin Server 12.1** 整理本地视频的 JPG、NFO 和 Trickplay。每个媒体库独立设置，默认关闭。

## 安装与使用

在 **控制台 → 插件 → 存储库** 添加 [Metadata Organizer 的 manifest 订阅地址](https://github.com/SaltedDCat/jellyfin-plugin-metadata-organizer/releases/latest/download/manifest.json)。然后在插件目录安装 **Metadata Organizer** 并重启，也可以按下面步骤手动安装。

1. 将安装包里的 `meta.json`、`Jellyfin.Plugin.MetadataOrganizer.dll` 和 `runtime/` 一起解压到 Jellyfin 数据目录下的 `plugins/Metadata Organizer_0.0.9/`，重启服务。
2. 在 **控制台 → 媒体库 → 管理媒体库** 先勾选 **将媒体图像保存到媒体所在文件夹** 和 **将进度条预览图保存在媒体旁边**，再勾选 **将视频元数据保存到子目录**。取消任一前提会同时取消子目录开关，保存后生效。升级时，缺少前提的旧配置停止向子目录写入和迁移，已整理的文件继续可读。勾选后，视频的 NFO、JPEG 图片和已启用生成的 Trickplay 随媒体保存。是否提取 Trickplay 仍由该库的提取选项控制。
3. 在 **控制台 → 计划任务 → Metadata Organizer** 运行 **迁移媒体文件元数据到子目录**。可手动运行或自行设置触发器。日志按视频统计已迁移、跳过、冲突和失败。

在已启用子目录存储的库中，本地 `.strm` 入库时会检查 `trickplay/<文件名>.trickplay/` 和媒体旁的 `<文件名>.trickplay/`。如果条目缺少 Trickplay 索引，插件会用已有的 JPEG 图块登记到当前媒体源，供进度条预览使用。

**控制台 → 计划任务 → Metadata Organizer → 补登记 STRM 进度条预览图** 可为已经入库的 STRM 补登记，适用于更换媒体文件后条目 ID 改变、或图块晚于 STRM 到达的情况。默认每天按服务器本地时间 04:00 执行，也可手动运行或调整触发器。该任务只补登记缺少索引的 STRM，直接复用磁盘图块。与 STRM Trickplay 同时启用时，入库和计划任务都读取持久化索引，播放仍可使用 STRM Trickplay 提供的图块。

```text
节目/
├── tvshow.nfo
├── poster.jpg
└── Season 01/
    ├── season.nfo
    ├── poster.jpg
    ├── 节目 S01E01.mkv
    ├── metadata/
    │   ├── 节目 S01E01.nfo
    │   └── 节目 S01E01-thumb.jpg
    └── trickplay/
        └── 节目 S01E01.trickplay/
            └── 320 - 10x10/
                └── 0.jpg
```

迁移任务处理视频旁的元数据和服务器内部登记到视频的 JPEG 原图、Trickplay。缺少本地 NFO 时，普通视频从当前条目导出 NFO，附加视频跳过导出并继续迁移图片和 Trickplay。附加视频已有的 NFO 照常迁移。迁移会独立处理剧集的每个文件版本，包括在常规列表中整组隐藏的剧集。媒体旁的 NFO 优先，校验后覆盖子目录中的目标并继续迁移 Trickplay。独立电影同时有同名 NFO 和 `movie.nfo` 且两者内容不同时，使用同名 NFO 并保留两个来源。JPEG 和 Trickplay 内容冲突时保留两份，具体路径写入日志。若原图仍有其他条目引用，任务会保留来源。节目、季和合集继续沿用 Jellyfin 原有布局。

关闭某个库的开关后，新写入恢复该库原有的保存设置。在插件已安装的情况下，已经整理的文件继续可读。服务进程需要对参与迁移的目录有读写权限。

## 构建安装包

使用 .NET 10 SDK，将 `JellyfinDir` 指向 **12.1 服务端的程序集目录**（官方镜像中为 `/jellyfin`）。项目直接引用该版本的服务端实现，并使用 Lib.Harmony 2.4.2 适配路径方法。

```sh
dotnet restore src/MetadataOrganizer.csproj
dotnet msbuild src/MetadataOrganizer.csproj -t:PackagePlugin -p:Configuration=Release -p:JellyfinDir=/path/to/jellyfin
```

安装包为 `src/bin/Release/net10.0/MetadataOrganizer-0.0.9.zip`。离线构建可在还原和构建时传入 `-p:HarmonyDll=/path/to/net10.0/0Harmony.dll`。升级 Jellyfin 时须重新核对服务端接口，当前插件校验的版本为 12.1。

## 发布

推送版本标签（例如 `v0.0.9`）后，GitHub Actions 使用官方 Jellyfin 12.1 程序集构建，向对应的 GitHub Release 发布 ZIP 和 `manifest.json`。数字版本标签自动决定 DLL 和插件清单版本，订阅地址始终指向最新正式 Release。其他标签按源码声明的版本打包为预发布，可使用该 Release 单独提供的 manifest。

## 本地测试实例

本次验收使用 `jellyfin-test/` 内的 Compose 配置和合成媒体。该目录已被 Git 排除。实例端口为 `18096`，测试账户信息保存在该目录下的 `test-login.json`。独立数据库卷支持 SQLite 文件锁，停机快照保存在 `jellyfin-test/config/data/`。可在项目根目录运行以下命令管理实例：

```sh
docker compose -p metadata-organizer-test -f jellyfin-test/compose.yaml up -d
docker compose -p metadata-organizer-test -f jellyfin-test/compose.yaml stop
```

可使用 `python3 tests/verify_instance.py` 复查该测试实例。脚本读取媒体库开关、图片、每种分辨率的播放列表和图块，并比对节目、季和对照库原始文件的 SHA-256。
