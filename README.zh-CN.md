# Hi3Helper.Plugin.NeteaseGames

[English](README.md)

面向 [Collapse Launcher](https://github.com/CollapseLauncher/Collapse) 的**网易游戏**独立插件仓库，采用 **可复用发行商 Core + 每游戏一个薄 NativeAOT 插件** 架构。

无需安装网易官方 `PCLauncher` —— 游戏自动检测、全新安装、全层级原生增量更新、修复、完整性校验与游戏直启均在 Collapse 内原生完成。

## 已支持的游戏

| 游戏 | 插件 DLL | 区服 | 能力 |
|---|---|---|---|
| 《遗忘之海》/ **Sea of Remnants** | `SoR.dll` | 中国大陆 | 自动检测 · 全新安装 · 原生全层级增量更新（引擎 + 增量 + 基础 + 着色器）· 修复 · 直启 · 公告/轮播/社交 · 原生设置页 · 5 语界面 · 完整性导出 |

## 核心特性

- **纯插件全新安装**
  - 直接从网易官方 CDN 下载并装配全部四层存储载荷（引擎 `mini_pack`、`Patch*.mpk` 基础分卷、`ResourceExA*.mpk` 着色器分卷以及 `mpk_script` / `mpk_medium` / `mpk_indep` 增量分卷）。
  - 使用零外部依赖的纯 C# B-tree 写入器生成官方格式 SQLite 3 索引（`Patch.mpkinfo`、`ResourceExA.patchinfo`）、带 16 字节 MD5 校验尾的二进制 v4 `ResourceExA.mpkinfo`，以及全套厂商记账文件（`pkgversion`、`pkgcheck`、`latest_engine_ver`、`gameversion`、`versiondata.json`、`patchmd5_windows64_normal.txt`）。
  - 全新安装后直启进入游戏，无额外游戏内重下或修复弹窗。
- **原生全层级增量更新**
  - **引擎（`mini_pack`）更新**：结合本地 `Engine\md5_engine.txt` 的 64 位哈希与文件大小比对变更（精确捕获 `Built.version`、`dump.config`、`Resources.mpkinfo`、`ResourceExA/B.mpk` 与引擎 DLL 等同体积改内容文件），并在落盘后刷新全部引擎衍生记账。
  - **增量 MPK 更新**：按远端清单替换变更分片与索引，并校验分片布局下界。
  - **基础层与着色器层增量补丁**：对比本地 `Patch.mpkinfo` / `ResourceExA.patchinfo` 与远端资源清单，仅下载包含变动资源的最小 `big_common` / `big_shader` 块集合，将变动资源切片追加到尾部 shard 末尾（原有已提交区间全程只读不改写），最后原子替换索引文件。
- **直启与登录态透传**
  - 按官方参数契约直接拉起 `Engine\Binaries\Win64Release\ywzh.exe`，同时跟踪 `ywzh.exe` 与 `ywzh_.exe` 进程生命周期；可选通过 DPAPI（`CurrentUser`）加密保存并按次注入 UniSDK 登录态。
- **下载链路加固与原生界面**
  - 完整适配 Collapse 插件 ABI `v0.1.7.0`（`Update1`–`Update7`）：单槽位 FIFO 逐文件进度环序列化（`NeteaseGamesPerFileProgressTracker`）、全局 `SpeedLimiterService` 限速、严格 HTTP 206 `Content-Range` 校验、512 MiB 磁盘空间预检与跨进程目录锁。
  - 原生 `GameSettingsPage`（DX12/DX11 后端、PSO 预编译缓存、登录态开关、并发下载数 1–8、自定义背景）与零反射 5 语动态本地化（`zh-CN` / `zh-TW` / `en-US` / `ja-JP` / `ko-KR`）。
  - 暴露 `CheckGameIntegrity` 与 `RepairGame` 原生导出，支持原子输出 JSON 校验报告。

## 在 Collapse 中安装

1. 从 [GitHub Releases](https://github.com/Vohrt/Hi3Helper.Plugin.NeteaseGames/releases) 下载最新 `SoR_<version>_API-0.1.7.0_<date>.zip`。
2. 在 Collapse 启动器插件管理中导入该压缩包并重启 Collapse。
3. 后续版本将通过 `release` 自更新分支（`SoR/manifest.json`）自动推送更新。

## 仓库结构

```text
Hi3Helper.NeteaseGames.Core/    可复用发行商 Core（协议、下载、分卷装配、增量补丁、直启、媒体、设置、本地化、完整性）
Hi3Helper.Plugin.SoR/           《遗忘之海》薄插件（SoR.dll + 内嵌图标/海报 + 发布配置）
Hi3Helper.NeteaseGames.Tests/   xUnit v3 单元测试与集成测试套件（304 项）
Hi3Helper.Plugin.Core/          Collapse 上游插件 ABI 子模块（v0.1.7.0，只读）
Directory.Build.targets         子模块版本隔离 + 编译期 PluginVersion.g.cs 生成
CompileAOTAndShip.bat           本地一键 NativeAOT 发布、打包索引与双门禁验证
scripts/                        PE32+ 包内容门禁与真实 COM vtable ABI 冒烟脚本
tools/Indexer.exe               官方 Collapse PluginPackerAndIndexer v1.3.0（.NET 11）
docs/
  ARCHITECTURE.md               架构设计、四层存储模型、全新安装与增量更新管线、ABI 门禁
  PROTOCOL.md                   已验证的网易 h74 / Messiah CDN、清单、索引格式与启动契约
```

## 文档

- [架构设计](docs/ARCHITECTURE.md) — Core 与薄插件分层、四层存储模型、全新安装与全层级增量更新流程、下载加固与 COM ABI 基线。
- [网易协议规范](docs/PROTOCOL.md) — 端点与 URL 签名、`HEX_` 信封、清单结构、v1/v4 二进制与 SQLite `*.mpkinfo` 格式、厂商记账文件与直启契约。

## 构建、测试与打包

**环境要求**：`.NET 11 SDK`、Visual Studio 2022/2026 C++ 桌面开发工具链（NativeAOT 链接器 `link.exe`）、Windows x64。

```powershell
# 1. 全配置托管编译检查（应 0 错误 0 警告）
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Debug
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Release
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c ReleaseNoReflection

# 2. 运行全部 xUnit v3 单元测试
dotnet build Hi3Helper.NeteaseGames.Tests\Hi3Helper.NeteaseGames.Tests.csproj -c Release -p:Platform=x64
dotnet exec Hi3Helper.NeteaseGames.Tests\bin\x64\Release\net11.0\win-x64\Hi3Helper.NeteaseGames.Tests.dll

# 3. 本地一键 NativeAOT 发布 + Indexer + 包门禁与 COM ABI 冒烟
.\CompileAOTAndShip.bat 1 2

# 4. 手动 NativeAOT 发布（务必使用 /p:PluginVersion=...，切勿传全局 /p:Version=... 或 --no-restore）
dotnet publish Hi3Helper.Plugin.SoR\Hi3Helper.Plugin.SoR.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.2.0 -o .\publish_output
.\tools\Indexer.exe .\publish_output
.\scripts\Test-NeteaseGamesPackage.ps1 -PublishDir .\publish_output -Game SoR -ExpectedPluginVersion 1.2.0
.\scripts\Test-NeteaseGamesNativePlugin.ps1 -DllPath .\publish_output\SoR.dll -Game SoR -ExpectedPluginVersion 1.2.0
```

## 正式发版流程

通过 GitHub Actions 手动触发 [`.github/workflows/release.yml`](.github/workflows/release.yml)（参数：`game` / `version` / `publish_profile` / `prerelease`）：

1. 编译并运行全量单元测试；
2. 以 `/p:PluginVersion=<version>` 执行 NativeAOT 发布，非 Debug 自动清理 PDB 并运行 `tools/Indexer.exe`；
3. 执行 PE32+ 无 CLR 头包门禁、清单 MD5 校验及真实 COM vtable ABI 冒烟（覆盖 5 语切换、设置页与完整性导出）；
4. 发布 GitHub Release（`SoR@v<version>`），并同步更新 `release` 自更新分支 `SoR/` 目录。

## 接入新的网易游戏

每款游戏只需新增一个引用 `Hi3Helper.NeteaseGames.Core` 的薄工程：

1. 新建 `Hi3Helper.Plugin.<短名>/`，设置 `AssemblyName = <短名>`，放入内嵌 `icon.png` / `poster.jpg`、区服预设、`Exports*.cs` 与 `SelfUpdate.cs`。
2. 在 `.github/workflows/release.yml` 与 `CompileAOTAndShip.bat` 中注册该游戏即可。

## 安全与隐私约定

- 从不关闭 TLS 证书校验（所有 HTTP 客户端统一由 `NeteaseGamesHttp.CreateClient` 创建）。
- 可选保存的 UniSDK 登录态（`session.dat`）采用 Windows DPAPI（`CurrentUser`）加密存储，且仅在启动游戏进程前后短暂注入环境变量。
- 所有远端清单路径落盘前均经 `ResolveTargetPath` 严格校验，防止目录穿越。
- 卸载受跨进程目录锁与运行中进程检测保护，仅清理已确认游戏目录内的受管路径。

## 许可证

[MIT](LICENSE)
