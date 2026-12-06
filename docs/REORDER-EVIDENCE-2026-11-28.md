# 当前轮次官方 patch/reorder 取证（2026-11-28）

> 证据目录：`D:\sor-reorder-evidence`。本文只记录本次可复算事实，不把一次普通 patch 更新
> 误称为“完全空目录的首次安装”。

## 捕获范围

当前线上轮次：

```text
line0         20261127122343448
patch version 6867089
base_version  20261125053420498
engine        261109093006_e67af174a_release
```

隔离启动器副本位于 `D:\sor-reorder-evidence\Win64Release`，HKCU 注册表曾临时指向该副本；
原 HKCU 值已恢复为 `C:\Program Files\ywzh_launcher` 与既有官方游戏目录。启动器实际对既有
10 月官方安装执行了一次当前轮次 patch，并在 `05:30:19` 写出完整的新轮次记账。

保存内容包括：

- 8 份当前公开清单；
- patch/reorder 前后相关状态、索引和分卷大小清单；
- 当前官方 `Patch.mpkinfo` / `ResourceExA.patchinfo` / `ResourceExA.mpkinfo`；
- 提权启动器进程内存区域、网络连接快照、下载 URL 与 reorder telemetry。

## 已完成后的厂商记账

```text
pkgversion        6743677
gameversion       CN_windows_6f2aa3354_6743677_6867089
pkgcheck          2462448220628315564
latest_engine_ver 202611121627
fenbao_mode       0
versiondata.json  {"package_version": 6743677, "patch_version": "6867089"}
Built.version     261109093006_e67af174a_release
```

这些值来自官方启动器实际写入的磁盘，不是猜测。它们解决了“完整厂商记账来源”中的样本问题，
但尚不能证明每个未来轮次如何仅凭公开清单推导 `pkgversion` / `pkgcheck` / `gameversion` 的 hash 段。

## 目标物理布局

当前官方落盘索引：

| 索引 | 行数 | 有效资源 | 分卷 | SQLite |
|---|---:|---:|---:|---|
| `Patch.mpkinfo` | 234,366 | 231,898 | 129 (`max_index=128`) | `integrity_check=ok` |
| `ResourceExA.patchinfo` | 174,723 | 174,721 | 17 (`max_index=16`) | `integrity_check=ok` |

基础层按 `(shard, offset)` 恢复的资源序列映射回 `bigpatchlist`，得到 10,444 个唯一 chunk、
11,666 个 chunk run；着色器层映射回 `bigshadercachelist` 得到 922 个唯一 chunk、2,021 个 run。
序列开头为 `r_7850 → r_7851 → Char_4 → …`，着色器序列开头为 `dx12_492 → …`。

与公开候选顺序的关系：

| 检验 | 结果 |
|---|---:|
| 基础 chunk 序列与 `bigpatchlist` JSON 顺序相邻一致 | 0 |
| 着色器 chunk 序列与 `bigshadercachelist` JSON 顺序相邻一致 | 0 |
| 物理顺序与 `sort_map` weight 的 Pearson | 0.010956 |
| 物理顺序与 `sort_map` weight 的 Spearman | 0.010577 |
| weight 在物理顺序中保持单调 | 6,276 / 12,506 |

因此当前目标排列仍不能由 JSON 顺序、chunk 数字/字典/大小/hash 顺序或 `sort_map` 权重推导。

## reorder telemetry 的边界

捕获到的完整 `patchmpk_reorder` 报告为：

```text
state=first_patch_check
reason=is_first=False
sort_map_file=None
sort_map_entries=0
reorder_list=None
reordered_mpk_indices=None
task_count=0
```

这说明本次运行**没有执行 sort-map reorder**；它是从 10 月已有官方安装执行普通 patch 更新。
所以：

- 不能用这次内存报告证明“全新安装不需要 reorder”；
- 也不能用 `reordered_mpk_indices=None` 推导目标布局；
- 但已经获得当前轮次官方接收的**最终磁盘布局与完整记账**。

## 对修复计划的影响

1. 当前目标索引可作为一个轮次的权威回归样本，用来验证未来装配器是否逐资源匹配
   `(shard, offset, size, hash)`、分卷数、长度和 meta。
2. 当前证据**没有给出一个可从公开 CDN 计算排列的公式**。装配器不能凭 `sort_map`
   或 chunk JSON 顺序重新开放 `Install`。
3. 若选择“随插件发布每轮官方布局映射”，需要额外解决版权/体积/轮次同步与来源问题；
   若坚持纯公开数据生成，仍必须捕获一次真正 `is_first=True` 的全新安装，并取得
   `reorder_list` / `reordered_mpk_indices` / `fenbao_migration_map` 的非空值。
4. 当前 `IsVendorLayoutVerified` 闸门继续保持关闭。
