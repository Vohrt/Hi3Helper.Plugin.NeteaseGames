# 当前轮次 `sort_map` 复核（2026-11-28）

> 本报告只记录当前线上轮次 `20261127122343448` 的可复算结论，旧版
> `PROTOCOL-VERIFIED.md` 中“`sort_map` 是临时文件、插件不需要”的判断已失效。

## 结论

公开清单**不能**单独生成游戏接受的基础层／着色器层分卷布局。

当前轮次的 8 份公开清单均可下载、解密和解析：

- `patchmd5`、`sort_map`、`preload_list`、`patchlist_mpk`、`shadercachelist_dx12`；
- `big_{line0}` 与 `big_{base}` 下的 `bigpatchlist`、`bigshadercachelist`。

它们给出全部资源的路径、大小和 64 位 hash，以及 `big_common` / `big_shader` 分块成员关系；但没有给出：

- 10,447 个基础分块排列成官方 `PatchN.mpk` 的全局顺序；
- 922 个着色器分块排列成官方 `ResourceExAN.mpk` 的全局顺序；
- `reordered_mpk_indices` / `fenbao_migration_map` 等价的 runtime 目标状态。

因此当前安装器保持在下载前拒绝 `Install`，`IsVendorLayoutVerified` 不得打开。

## `sort_map` 的精确语义

13 位整数是：

```text
5,000,000,000,000 + lane * 10,000,000,000 + lane 内此前资源大小累计值
```

其中 `lane ∈ {0..6}`。按 lane 分组、按 weight 升序、以 `patchlist_mpk` 的 size 累加：

| 轮次 | 精确命中 | 总数 | 不匹配 |
|---|---:|---:|---:|
| 当前 `20261127122343448` | 12,507 | 12,507 | 0 |
| 10 月 `20261026174908718` | 12,503 | 12,503 | 0 |

当前 7 路合计 3,635,311,120 B，每路约 500 MiB，均不超过 524,288,000 B。它描述的是热点资源的读取优先级及路内累计偏移，更像 `EnableSequencedIO` / `patchmpk_reorder` 的输入，而不是 `(shard, offset)`。

`sort_map` 只覆盖 12,507 / 231,901 = **5.393%** 的基础资源路径、**5.668%** 的基础资源字节，与着色器路径集合 **0 条命中**。它不能描述完整布局。

以 10 月官方 `Patch.mpkinfo` 为历史对照：

| 检验 | 结果 |
|---|---:|
| 物理 `(shard, offset)` 顺序与 weight 的 Kendall τ | 0.003697 |
| 相邻 weight 在物理顺序中下降 | 5,030 / 12,502 |
| lane 累计偏移等于实际 shard 内偏移 | 0 / 12,503 |
| 简单 `shard * 容量 + offset` 公式命中 | 0 / 12,503 |
| 官方分块全局顺序对数字名／JSON／字典／大小／hash 的 Spearman | −0.0119 ～ +0.0102 |

故已排除：weight 顺序等于官方物理顺序、每个 lane 对应一个磁盘分卷、按 chunk 数字/JSON/字典/大小/hash 排序装配，以及“chunk 池顺序 + 524,288,000 B 容量”复现官方布局。

## `preload_list`

两轮均解为 `[2500]`，对应 `mpk_medium/Patch2500.mpk` 的小型预取包；它是下载优先级列表，不是基础层／着色器层分卷布局。

## 下一步的唯一硬阻塞

必须捕获一次当前轮次真实 reorder 的前后状态：

1. 保存输入快照：8 份公开清单与本轮 `patchmd5`。
2. 在首次 `BIG_PATCH` / `FINISH_PATCH_MPK` / reorder 时捕获：
   - `reordered_mpk_indices`；
   - `fenbao_migration_map`；
   - `PendingBatch`（`fenbao_name`、`batch_id`、`data_size`、`is_chunked`）；
   - `first_patch_force_reorder`、`no_need_reorder`、`skip_no_sort_map`；
   - `_rescue_sort_map`、`use_sort_map`、`excluded_files`、`small_file_list`、`bigfile_data`；
   - 本地/远端 `bigpatchmd5`、`shadercachelistmd5`、`bigshadercachelistmd5`。
3. 保存 reorder 前后的 `Patch.mpkinfo`、`ResourceExA.patchinfo`、版本记账、所有分卷大小和首尾摘要、`FenbaoTmp_*` 写入顺序。
4. 记录 reorder 开始后的全部 `big_common/*`、`big_shader/*`、`Patch2500.mpk` 请求。
5. 用解密后的 `info0` 恢复每分卷 `(shard, offset)` 资源序列，映射回 chunk，再与 runtime 状态计算精确命中率和 Kendall τ。

只有这组数据能证明 reorder 的输入、目标排列和客户端接受的布局契约。未取得之前不得重新开放 `Install`。
