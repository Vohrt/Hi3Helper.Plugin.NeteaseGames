# Hi3Helper.Plugin.NeteaseGames

[English](README.md)

Collapse Launcher 的**网易游戏**插件仓库：**一个发行商 Core + 每个游戏一个独立薄插件**。

> 每个游戏均编译为独立 NativeAOT DLL、独立发布 zip 与独立的 `release` 分支自更新目录，玩家只需安装自己游玩的游戏插件。

## 已支持的游戏

| 游戏 | 程序集 / 短名 | 工程 | 能力状态 |
|---|---|---|---|
| 《遗忘之海》/ Sea of Remnants | **`SoR.dll`** | `Hi3Helper.Plugin.SoR` | 自动检测 / 版本判定 / **全新安装** / 增量更新 / 修复 / 直启 / 公告轮播与社交 / 原生设置页 / 完整性校验与修复（均已真机验证） |

## 平台与 ABI 基线

- **运行时**：`.NET 11` NativeAOT（`win-x64`）
- **Collapse 插件 ABI**：`Hi3Helper.Plugin.Core` **`v0.1.7.0`**（`Update1`–`Update7`：逐文件进度回调、全局限速服务、原生 `GameSettingsPage`、5 语动态本地化 `SharedStatic.PluginLocaleCode`、模块路径接口）
- **版本隔离**：`Directory.Build.targets` 通过 `/p:PluginVersion=...` 生成编译期 `PluginVersion.g.cs`（兼容标准与 `NoReflection` NativeAOT），防止覆盖子模块 `PluginStandardVersion`（`0.1.7.0`）

## 核心特性

- **纯插件全新安装已打通（2026-12-06 线上 S2 `6929327` 真机验收）**：
  1. 补齐二进制 v4 着色器索引 `LocalData\Patch\ResourceExA.mpkinfo`（含 16B MD5，跨 3 套官方安装 524,169 / 524,169 条逐位验证）；
  2. 移除 `ResourceExA.patchinfo` 中指向不存在 `info1` 的错误 `meta["status"] = {"suffix": 1}`；
  3. 补齐 SQLite 目录占位行 `INFO_ISDIR`（`value[18] = 1`）；
  4. 从下载的引擎载荷确定性提取全套厂商记账（`pkgversion` / `pkgcheck` / `latest_engine_ver` / `fenbao_mode` / `patch_info` / `dxmode` / `cur_driver` / `gameversion` / 双份 `versiondata.json` / `patchmd5`）。
  - 线上 S2 144/12 插件式分卷直启 `ywzh.exe` 实测：**0 个 `*.tag`、`tmp_file` 峰值 0 B、索引与 MD5 零改写、内存 3,913 MB 直进登录与公告界面**。完整取证见 [docs/FRESH-INSTALL-VERIFIED-2026-12-06.md](docs/FRESH-INSTALL-VERIFIED-2026-12-06.md)。
- **下载链路加固**：单槽位 FIFO 逐文件进度序列化（`NeteaseGamesPerFileProgressTracker`）、Collapse 全局 `SpeedLimiterService` 限速接入、HTTP 206 `Content-Range` 严格校验、512 MiB 磁盘空间预检与跨进程目录锁（`NeteaseGamesDownloadSpace`）。
- **原生 `GameSettingsPage` 与 5 语动态本地化**：零反射 5 语（`zh-CN` / `zh-TW` / `en-US` / `ja-JP` / `ko-KR`），支持图形 API（DX12/DX11）、PSO 预编译缓存、UniSDK 登录态注入、并发下载数（1–8）与自定义背景。
- **原生完整性导出**：暴露 `CheckGameIntegrity` 与 `RepairGame`（PE 导出 + `TryGetApiExport`），支持原子写入 JSON 报告。

## 仓库结构

```text
Hi3Helper.NeteaseGames.Core/     发行商 Core（协议/下载/装配/启动/媒体/设置/本地化/完整性）
Hi3Helper.Plugin.SoR/            薄插件：Sea of Remnants（程序集 SoR.dll）
Hi3Helper.NeteaseGames.Tests/    xUnit v3 单元测试套件
Hi3Helper.Plugin.Core/           Collapse 上游 ABI 子模块（v0.1.7.0）
Directory.Build.targets          子模块版本隔离 + 编译期 PluginVersion.g.cs
CompileAOTAndShip.bat            一键本地 NativeAOT 编译 + 索引 + 门禁验证
scripts/                         PE32+ 包门禁与真实 COM vtable ABI 冒烟脚本
tools/Indexer.exe                官方 Collapse PluginPackerAndIndexer v1.3.0（.NET 11）
docs/                            协议实测与真机验收记录
```

## 构建与验证

```powershell
# 1. 全配置托管编译检查（应 0 错误 0 警告）
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Debug
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Release
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c ReleaseNoReflection

# 2. 单元测试
dotnet build Hi3Helper.NeteaseGames.Tests\Hi3Helper.NeteaseGames.Tests.csproj -c Release -p:Platform=x64
dotnet exec Hi3Helper.NeteaseGames.Tests\bin\x64\Release\net11.0\win-x64\Hi3Helper.NeteaseGames.Tests.dll

# 3. 一键 NativeAOT 编译 + 索引 + 包/COM 门禁
.\CompileAOTAndShip.bat 1 2

# 4. 手动发布（务必使用 /p:PluginVersion=...，切勿传全局 /p:Version=... 或 --no-restore）
dotnet publish Hi3Helper.Plugin.SoR\Hi3Helper.Plugin.SoR.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.1.0
.\tools\Indexer.exe Hi3Helper.Plugin.SoR\publish\Release
.\scripts\Test-NeteaseGamesPackage.ps1 -PublishDir Hi3Helper.Plugin.SoR\publish\Release -Game SoR -ExpectedPluginVersion 1.1.0
.\scripts\Test-NeteaseGamesNativePlugin.ps1 -DllPath Hi3Helper.Plugin.SoR\publish\Release\SoR.dll -Game SoR -ExpectedPluginVersion 1.1.0
```

## 发版流程

通过 GitHub Actions 手动触发 `.github/workflows/release.yml`（`game` / `version` / `publish_profile` / `prerelease`）：
1. 运行全量单元测试；
2. 以 `/p:PluginVersion=<version>` 执行 NativeAOT 发布，非 Debug 自动清理 PDB 并运行 `tools\Indexer.exe`；
3. 运行 `Test-NeteaseGamesPackage.ps1` 与 `Test-NeteaseGamesNativePlugin.ps1` 双门禁；
4. 发布 GitHub Release（`SoR@v<version>`），并将 `manifest.json` 及其引用的全部资产推送至 `release` 自更新分支 `SoR/` 目录。

## 安全约定

- **从不关闭 TLS 证书校验**：所有请求走 `NeteaseGamesHttp.CreateClient`。
- 登录态（若保存）用 **DPAPI（CurrentUser）** 加密存 `session.dat`，且只在启动游戏前后短暂注入环境变量。
- 远端清单路径落盘前严格校验不逃出安装目录。
- 卸载受目录锁与运行中进程保护，仅删除确认游戏目录内的受管文件。

## 许可证

[MIT](LICENSE)
