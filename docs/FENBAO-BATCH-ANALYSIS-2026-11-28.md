# 首装 fenbao 批次调度逆向（2026-11-28）

> 输入：`D:\sor-fresh-evidence\before\incremental\104` 份增量 SQLite 索引、
> 当前轮次公开清单、进程内存 URL/telemetry、最终官方索引。
> 输出：`D:\sor-fresh-evidence\logs\fenbao-batch-segments.json`、
> `fenbao-telemetry-objects.jsonl`、`fresh-chunk-url-occurrences.tsv`。

## 已恢复的事实

从 104 个增量索引快照按 rowid 差集恢复出 **14,032 个 chunk 段**、**10,444 个唯一 chunk**：

- 每个有效资源都能映射回当前 `bigpatchlist`，未命中为 0；
- `size=0` 的索引行全部是目录占位；
- 126 个基础分卷内部 **13,906 / 13,906** 对相邻段首尾相接、零空洞；
- 大多数分卷最终约 524–526 MB；
- shard 8 从未出现，`Patch8.mpk` 也从未创建；上一轮“既有安装更新”中 `Patch8.mpk` 存在；
- 每个 chunk 通常 1 段（6,868 个）或 2 段（3,566 个），极少数 3–4 段；重复段大多仍在同一分卷；
- 每批并行推进约 8–10 个分卷，初始 shard 轮转没有固定周期，只是下载完成顺序；
- Orbit 下载任务报告 `dl_files=50`、`dl_params_threadnum=8`；内存日志没有具体 `fenbao_name` / 目标分卷 / batch 表。

## 已排除的确定性规则

| 假设 | 结果 |
|---|---:|
| `bigpatchlist` JSON 顺序与批次序列 Spearman | 0.00337 |
| 内存 URL 首次出现顺序与批次序列 Spearman | −0.00856 |
| rank mod 8/10 | 各桶均匀，无轮转 |
| chunk 数字名排序命中官方 shard | 80 / 10,444 = 0.77% |
| chunk 大小排序命中 | 104 / 10,444 = 1.00% |
| 厂商 hash 排序命中 | 64 / 10,444 = 0.61% |
| 路径 MD5 排序命中 | 89 / 10,444 = 0.85% |
| hash/numeric 对 8、9、10、126、127 取模命中 | 0.61%–0.90% |
| 分卷内 chunk 顺序与数字名/大小/hash 的 Spearman | 大多约 −0.25～+0.25，无稳定规律 |
| `sort_map` 生成布局 | 首装 telemetry 明确 disabled：`sort_map_available=0`、`sort_map_entries=0`、`use_sorted=0`、`use_seqio=0`、`reorder_list=None` |

内存中能找到 `PendingBatch`/`FenbaoTmpPatchMpk` 的类定义和格式串，以及任务级
`fenbao_mode` / 下载器报告；未找到可复算的 chunk→分卷映射表或 `fenbao_name` 具体值。

## 决定性的反证

完全空目录首装与既有官方安装更新使用同一轮次清单，资源 hash、size、路径集合完全一致，
但官方产生两种不同物理布局：

| 项目 | 完全空目录首装 | 既有安装更新 |
|---|---:|---:|
| 基础分卷数 | 126 | 129 |
| 着色器 shard 分布 | 16 | 17 |
| 相同 `(shard, offset)` | 2,468 / 234,366 | — |

因此目标布局不是“当前公开清单 + 固定容量/排序规则”的纯函数；它至少依赖下载批次完成顺序、
安装历史或运行时 `fenbao` 状态。

## 结论

1. 当前证据可以**回放一次官方安装的批次写入过程**，但不能从公开 CDN 数据**预测**它。
2. 继续调整 `ShardCapacity`、chunk 顺序或索引自洽性不能解除安装阻塞。
3. `IsVendorLayoutVerified` 闸门必须继续保持关闭。
4. 若要支持纯插件全新安装，仍需以下之一：
   - 获得 `fenbao` 调度器的输入/随机源/批次表，并证明可复现；
   - 每轮发布权威布局映射并同步厂商记账；
   - 明确改为官方启动器接管首次安装/修复流程。
