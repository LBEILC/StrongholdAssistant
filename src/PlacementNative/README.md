# 进程内站位推理

助手在 Windows x64 进程内加载 `sa_placement.dll`。库只读宿主指定的权重，在 CPU 上逐步选择联合概率最高的干员、格子和朝向。输入相同且概率相等时按原槽位、行列、方向顺序取首项。矩阵和激活函数在 CPU 同时支持 AVX2 与 FMA 时启用相应指令，其余情况使用通用实现。

## 构建和验证

在本目录使用 x64 MSVC 版 Rust 工具链和本地 Cargo 缓存。依赖版本见 [Cargo.lock](Cargo.lock)。`serde_json` 负责权重头、请求和响应，启用浮点往返解析。`half` 用于把路线特征按上游规则舍入到半精度。

```powershell
cargo build --release --offline --locked
cargo test --release --offline --locked
```

产物为 `target/release/sa_placement.dll`。完整测试需另备 AlphaArk 的 `placement-v0.2.0.genrs`。在测试进程设置 `SA_TEST_WEIGHTS` 为该文件路径后执行以下命令。库本身不从环境变量读取模型。

```powershell
$expected = 'f97cef538b69e0e194a7924ef482cf2c3ec282c14700ec036704024c09bfa82a'
if ((Get-FileHash -Algorithm SHA256 -LiteralPath $env:SA_TEST_WEIGHTS).Hash -ne $expected) {
    throw '站位模型摘要不匹配'
}
cargo test --release --offline --locked -- --include-ignored
```

[测试](src/tests.rs)包含手写棋盘、逐字节预期响应、并发初始化与推理，以及输入和输出边界。预期响应取自移植库用固定权重的回归样例。

## 宿主接口

三个 C 导出函数使用 cdecl。路径和 JSON 均为 UTF-8，长度和容量按字节计，不含终止符。

```c
#include <stdint.h>
int32_t sa_placement_version(void);
int32_t sa_placement_init(const uint8_t *utf8Path, int32_t len);
int32_t sa_placement_run(const uint8_t *json, int32_t len, uint8_t *out, int32_t capacity);
```

- `version` 返回 1。宿主先核对权重文件的 SHA-256，再传给 `init`。库检查文件结构、张量和配套表，仅支持该版 SHGENRS4 和 `act3autochess@V3_1_1`。
- `init` 成功返回 0。完整载入后才替换已有模型，重载失败保留旧模型。并发请求共享只读模型，每次独立解码。
- `run` 成功时返回写入的正字节数。调用方须保证指针有效，输入连续可读，输出独占可写。路径最多 128 KiB，请求最多 1 MiB。未初始化、无效输入、缓冲区不足及可捕获的 Rust 异常返回 −1，失败时不写输出。`init` 失败同样返回 −1。
- 请求沿用 AlphaArk `gen.rs` 的 `mode: "b"`，省略模式时默认选用它。必需数组为 `state.pieces` 和 `state.deployMap`，坐标为零基 `"行,列"`，地图为 19 行 21 列，最多编码 24 个槽位。格子类型为 `melee` 或 `ranged`。每组召唤物最多 24 个副本，路线最多 4096 条。
- 响应中 `plan` 的每行是 `[uid, "行,列", "朝向"]`。模型产出合法站位时 `src` 为 `greedy`。缺少可部署干员或候选未通过模型规则时沿用上游的 `src: "start"`，并在 `fallback` 给出原因。宿主仍需校验实际棋盘约束。响应不含耗时，`vStart`、`vPick`、`gain` 和 `plans` 为 null。

## 来源与许可

2026-12-23 从 AlphaArk v0.3.1 的 `engine/src/gen.rs` 移植特征、CPU 推理与站位检查，从 `engine/src/lpfeat.rs` 移植与站位有关的卫戍层数特征，按 `engine/src/jsv.rs` 改写 JSON 真值判断。改动包括限定权重版本、改用切片运算和运行时指令检测、增加输入检查、并发管理与 C 接口。省去随机采样、评分器、训练、调试、服务与游戏环境。未引入上游项目可执行文件。

据 AlphaArk 随附的 LICENSE 和 NOTICE.md，其源码由 AlphaArk 作者及贡献者以 GPL-3.0-or-later 提供，组合软件采用 [GPL-3.0-only](../../LICENSE)。上游另注明作品仅供学习交流与个人非商业使用，不提供担保。权重与评估报告由上游按 CC BY-NC 4.0 提供，游戏数据及其衍生数据归原权利人所有。本目录不附带权重、原始数据或评估报告。作品为非官方项目，与上海鹰角网络科技有限公司、Yostar 及关联方无关，未获其授权或认可。
