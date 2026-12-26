# 内置旁路与离线回放

## 内置页构建

使用 Node.js 24 和前端锁定的 Rolldown，在仓库根目录执行。已有前端依赖时可跳过安装。构建只读仓库中的引擎、适配代码与裁剪表，不需要参考目录或录包。

```powershell
npm.cmd --prefix src/ui ci --offline --ignore-scripts --no-audit --no-fund
node src/replay/build-embedded.mjs
```

产物只有 `out/embedded/live.js`。运行时由助手在自己的独立空白 WebView2 页面内使用，无需安装 Node、配置其他应用或连接网络。脚本只接收业务帧并在内存里推进对局，不采集、不写记录或快照。首次默认旁路，只有用户手动选择才使用截图，按配置记住。等待、异常、失联或缺少字段时不启用截图补值。

### 宿主调用

1. 空白页加载完毕后通过 `ExecuteScriptAsync` 执行整份脚本一次，应返回 JSON 字面量 `true`。每个页面独立维护一条来源。重新注入会重建所有状态和序号。
2. 按到达顺序串行调用 `globalThis.saLive(batch)`，其中 `batch` 是由宿主 JSON 序列化的数组。每项为 `{ t, dir, msg, data }`，依次是毫秒时间戳、方向（`s2c` 或 `c2s`）、整数消息号和标准 Base64 业务载荷。仅传服务端 300、302、306、328、354、379 和客户端 327、341，禁止传入原包、鉴权或身份事件。
3. 函数同步返回本批最后一次业务变化的完整快照，宿主执行 `JSON.stringify(globalThis.saLive(batch))` 后先解开 WebView2 返回的字符串，再校验内部 JSON，避免毫秒整数被 WebView2 改成科学计数法。无变化和空数组返回 `null`。首批尚无本席或版本时返回 `waiting`。快照含 `matchId`、`mode`（固定为 `passive`）、`status`、`gameVersion`、`round`、`fields`、`sequence`、`eventTime`。非就绪时 `fields` 为空对象。局号和序号为正整数，序号跨局递增，同批合并后可跳号。只改变时间的重复业务不更新序号。
4. 宿主分帧异常调用 `globalThis.saLive(null, 'invalid')`，断开调用 `globalThis.saLive(null, 'disconnected')`。活动局清退后以递增局号返回 `waiting`，宿主沿用该局号和序号发布对应状态，隔离迟到结果。重复清退不再推送。脚本遇到坏输入返回 `invalid` 并清空可见字段，显式清退或收到新开局前仍忽略旧同步。

### 异常后的开局核对

宿主收到脚本的 `invalid` 后会串行清退再处理下一批。批末空载荷与解码失败走同一条核对路径。可用 `dotnet run --project tools/HostStartupCheck -- --live-check <v3_1_1-single-full 匿名样本文件> recovery <新目录>` 验证第 3 回合空同步、异常清退和第 4 回合恢复。

302 同步没有可核验的全局唯一局号。`matchId` 只用于隔离回调。分帧异常，或批末 302 解码失败后紧接显式清退 `saLive(null)` 时，脚本可暂存最近一次完整本席同步的核对信息及 300 的开局字段、禁用信息和本席编队映射。只在内存中保留，清退后的第一条业务帧用掉这次核对机会。断开、重复清退、新开局或任一条件不符均放弃恢复。

仅当两次同步均能独立确认同一版本和席位，人数、血量、等级、本席实体、棋子、装备归属、位置及朝向全部一致，且场上至少有三人时，才考虑恢复。阶段须从决策进入同回合休整，或从战斗、协防进入下一回合决策或休整。接收时间须向前推进且间隔不超过 90 秒，阶段截止时间须向前推进且差值不超过 360 秒。这些条件是基于匿名样本的保守推断。通过后只恢复开局信息和身份映射，棋盘、商店、资金、建议和记录均按新读数处理。证据不足时只显示新帧能确认的信息。

只认 300 同步段或有效 302 的接收席，不使用观战 306 推断本席。版本只认编队映射或同步内容，不按日期推测。300 只提取游戏头、禁用表、编队键值、池尾策略、敌人类型及内嵌同步，整帧不交给读取玩家档案的引擎入口。内置页不接收房间消息，赛前候选保持未知，开局后展示正式 Ban。中途接入没有开局帧时不能补造地图或实际干员 ID。

### 正式旁路的可选字段

内置页的就绪快照在原有字段之外提供 `fields.live`，沿用 `passive`、`server` 证据格式。下表各项位于 `value` 内，缺项表示未知。调试预览不使用这些扩展，界面的 `replayTable` 仍仅含局号、序号、回合、棋盘、整备区、商店。

| 字段 | 取值依据 |
| --- | --- |
| `decision` | 本席决策阶段的悬赏、道具补给、机密商店或战术候选。按服务端序号保留未知位置，进入休整或战斗后清退。多人只显示候选池，已被队友选走的卡以游戏为准 |
| `strategyId` | 本席 300 编队池后的开局策略。本席 302、306、354 中可唯一识别的当前指令可更新策略，候选项不算。只输出对应版本的策略表 ID |
| `bossId`、`hiddenBossId`、`enemyTypes` | 300 常规及隐秘核心首领映射到宿主图鉴 ID，特训类型取尾部类型数组并排除固定的特异。第 15 回合显示隐秘核心首领。开局推荐仍按常规首领计算 |
| `bannedOperators` | 300 禁用映射中能按版本核对的普通干员名称。自选位和未知编号省略。独立于禁用盟约 `bans` |
| `phase` | 302 明示的 `prep`、`battle`、`assist`、`waiting` 或 `result`。只有休整阶段码 3 展示货架 |
| `hp`、`funds` | 与本席同回合完整盟约表关联的玩家段头。资金含 `money`、`level`、`upgradeCost`。从加载进入首回合或连续换回合时，首帧处于准备阶段才记录 `startMoney`。关店和资金分别判断 |
| `levels` | 本席本回合服务端盟约表的激活档位，按 `id` 与原有 `layers` 合并。激活档位 0 表示未激活，无叠层的盟约可以有档位 |

### 表与来源

[内置表](live/tables.json) 由 [提取脚本](live/extract-tables.mjs) 生成。数据来自 [Arknights Live v0.2.8 的 data 目录](https://github.com/c-x-b/arknights-live/tree/63375f884d2e2caddcffd923b1934e25c8174cbe/data)，游戏数据归上海鹰角网络所有。引擎来自 c-x-b 及贡献者，按 GPL-3.0-or-later 使用。提交和源文件 SHA-256 见 [清单](upstream.json)，许可与归属见 [NOTICE](../../NOTICE) 和 [ASSETS.md](../../ASSETS.md)。

仅取 10 份表的必要字段，包括 `versions` 的版本及目录、V3_1 与 V3_1_1 的 `chess-id-map`、`covenants` 和 `skill-info`（只取指令与策略 ID 的对应关系）、`char-names` 的角色键、`enemy-pool` 的类型键、`enemy-names` 中与[宿主敌人表](../../data/enemies.json)一致的 327 条 ID 和名称（去除首尾空白）。首领 ID 对应关系复用[宿主路线表](../../data/garrison_routes.json)的 `bossIds`。仅更新数据时执行 `node src/replay/live/extract-tables.mjs $env:SA_REPLAY_REFS`，原始文件按清单校验。

### 匿名验证

完成内置构建和下文的离线回放准备后，执行 `node --test src/replay/live/*.test.mjs`。测试在无 Node API 的独立脚本环境中加载实际产物，六份匿名样本逐帧与离线投影核对，另测同批合并、跨局、错误及清退。宿主原生页面集成单独验证。

## 离线状态桥

离线命令仅供开发和验收。默认选 `passive`，用户可主动选择 `screenshot`。两种模式互斥，失联、缺字段、解析失败和版本不符都不会切换或从另一来源补值。

## 在仓库根目录运行

使用 Node.js 24 和 `src/ui` 已锁定的 TypeScript。下例中的目录需要预先备好 [清单](upstream.json) 对应的静态表和六份匿名样本，文件名把清单路径中的 `/` 换成 `_`。工具不会下载文件。已有前端依赖可跳过第一行。

```powershell
npm.cmd --prefix src/ui ci --offline --ignore-scripts --no-audit --no-fund
$env:SA_REPLAY_REFS = 'docs/research/refs/arknights-live-028'
node src/replay/prepare.mjs $env:SA_REPLAY_REFS
$files = (Get-ChildItem $env:SA_REPLAY_REFS -Filter 'scripts_fixtures_records_fixture-*.jsonl' | Sort-Object Name).FullName
node src/replay/cli.mjs @files
node src/replay/cli.mjs --events $files[0]
node --test src/replay/*.test.mjs
node src/ui/node_modules/typescript/bin/tsc --noEmit --strict --target es2022 --module nodenext src/replay/bridge.mts
```

准备命令校验静态表和仓库内引擎的 SHA-256，源码按 LF 校验。只把静态表和转译后的引擎写到 `out/replay/`。样本测试另行校验六份原文件。上游版本及许可见 [NOTICE](../../NOTICE)。

输入限已匿名化的 schema 1 JSONL，要求记录头标明 `privacy=anonymized`、本席 1–4，鉴权帧载荷为空。标记本身不能证明已完成脱敏。默认每局输出一行 JSON，`--events` 输出记录头及逐帧快照。停录保留末次观测，不推断结算。解析失败输出 `invalid` 和行号，版本不符输出 `incompatible`，命令返回非零。请勿输入私人录包。

## 在调试宿主预览

在 Windows 仓库根目录完成上面的准备步骤，选择一份单局文件。下例将单行快照保存为 UTF-8，避免旧版 PowerShell 重定向时改成 UTF-16。

```powershell
npm.cmd --prefix src/ui run build
$snapshot = node src/replay/cli.mjs $files[0]
if ($LASTEXITCODE -ne 0 -or $snapshot -isnot [string]) { throw '需要一份单局旁路快照' }
$file = Join-Path (Resolve-Path out/replay) 'preview.json'
[IO.File]::WriteAllText($file, $snapshot, [Text.UTF8Encoding]::new($false))
$env:STRONGHOLD_STARTUP_CHECK_ROOT = (New-Item -ItemType Directory -Force out/replay/profile).FullName
dotnet run --project src/StrongholdAssistant.Host -c Debug -- --no-game --replay-state $file
```

宿主只读取本地业务快照。版本尚未识别的初始空帧显示等待，确认版本后才能就绪。只有旁路就绪时，消息桥的 `match().replayTable` 才提供局号、序号、回合以及本席棋盘、整备区、商店的值。旧快照没有的值为 `null`。

在「设置 → 游戏 → 对局数据来源」中手动切换。离线预览的截图模式只等待输入，不会连接游戏。复用同一临时资料根目录才能跨进程记住选择，宿主与命令行的模式文件互相独立。此入口仅限 Debug，普通启动不显示该开关。

## 模式与局次

```powershell
node src/replay/cli.mjs --mode screenshot
node src/replay/cli.mjs --mode passive
```

离线命令仅在 `out/replay/mode` 保存选择。选截图时拒读旁路文件。截图输入只通过测试适配层提供，见 [互斥和手动修正测试](bridge.test.mjs)，没有实际采集器。

- `openBridge(file)` 读取独立选择文件。`startMatch()` 递增本地局号，清空所有输入和修正。每个记录头开启一局。已有开局或回合后再收到新赛前或开局标记，也重建引擎。无法区分重连与新局时按新局处理。
- 为当前来源调用一次 `connect(mode)`，另一模式返回 `null`。生产者持有这次返回的回调，用 `publish(reading)` 提交当前完整视图，缺项留空。重复序号和旧回合不更新状态。`fail(reason, at)` 清除自动状态，原因可用 `disconnected`、`invalid` 或 `incompatible`。
- 用户调用 `select(mode)` 切换时清空自动状态。切换、失联、换局后旧回调均失效，即使切回原模式也需重新绑定。手动 `correct(key, value, at)` 按字段覆盖，传 `null` 撤销。敌情、层数、伤害、棋盘、整备区和商店修正仅在该回合生效，其余修正保留至换局。
- `snapshot()` 返回局号、模式、状态、版本、回合、来源序号和事件时间（毫秒）。每个字段带 `source`、`valid`、`confirmation` 和 `value`。未知为 `unknown`、无效、值为 `null`。显式空列表和实报零值仍有效。截图记作 `observed`，人工记作 `manual`。

## 旁路字段

| 字段 | 可用依据 |
| --- | --- |
| `opening` | 服务端 300 的模式和地图 ID。中途接入缺失时不猜测 |
| `banOptions` / `bans` | 802 赛前候选组与 300 正式禁用盟约分开。ID 去掉上游的 `Ship` 后缀。不推断禁用干员 |
| `enemies` | 同回合服务端波次的 ID、名称、数量及本地或全队范围。排除客户端预告、悬赏追加和路线推算 |
| `layers` | 本席本回合服务端同步过且有层数的盟约。保留已知零值，无层数和未同步项省略 |
| `damage` | 本席本回合首领伤害。客户端实报累计标记 `reported`，可能不完整。服务端结算以 `server` 标记并覆盖上报。排名、里程碑和其他席位不参与求和 |
| `board` | 本席棋盘干员数组，按行、列排列。每人含棋子 ID、实际干员 ID、阶数、精锐、位置、朝向和身上装备 |
| `bench` | `units` 为整备区干员，`items` 为未穿戴装备，分别按列排列 |
| `shop` | `state` 区分休整货架 `open`、免费三选一 `choice` 和已关闭 `closed`。前两者含资金、终端等级、升级费和当次商品列表 |

版本来自记录头或已到达的同步帧。只按文件顺序推进，不预读后续帧。等待帧也保留序号，同局迟到的等待帧不能覆盖已就绪的结果。调试界面只读展示本席棋盘、整备区和商店，未接入战绩、推荐或实时采集。

### 本席与确认时点

[适配层](board.mjs) 使用已校验引擎的解析器。只认 302 内与本席及回合一致、完整盟约表能唯一定位的玩家段，或同席同回合的 306 快照、354 回执。观战队友的 306、328 不改变本席。换局重建映射，换回合清空拥有表、布局、待确认布阵和货架。全局结算缺玩家段时布局未知。仅有 379 阵容、只收到请求或拥有表和布局不能逐个配对时，不推算站位。完整布局明确无人时输出有效空数组。

买卖、刷新、冻结、升级、配装或移动请求均保留上次确认值。328 没有回合号，只用本回合休整期最近一次 327 核对实体、种类、坐标、朝向，忽略条目顺序。吻合后用本席 328 的布局和同回合已确认的拥有表更新。缺请求或不吻合时等下一次完整同步。同回合内不推断丢包或交易原因。

### 坐标与游戏 ID

- 按 [FieldCell](../ui/src/lib/api/types.ts)、[棋盘地形](../ui/src/lib/field.svelte.ts) 和[引擎方向向量](vendor/arknights-live/attribution.ts)，本席棋盘 `x=2…5, y=3…9` 转为 `zone=board, col=y-3, row=5-x`。左上可部署范围从零起，向右增列、向下增行。方向 0～3 依次为 `up/right/down/left`，其余为 `null`。不做双人首领画面镜像。六样本中能核对普通地形的 7,056 次落位均在可部署格。城区首领回合按 `bossCells` 核对，列 5、行 0～2 在普通回合禁放，在首领回合允许部署。样本中有 164 次落位位于这三格。
- 整备区干员从 `(0,0)`、`(-1,-1)` 到 `(-1,-9)` 转为 `zone=bench, col=1-y, row=0`。超出十格的列为 `null`。物品行按 [FieldBenchItem 的读取方式](../ASPAssistant.Core/Services/FieldReader.BenchItems.cs) 单独从 0 计列，`col=-y`，超出 0～6 不填。整备区无朝向。召唤物和装置不计入干员。
- `chessId` 和 `elite` 由相同版本的棋子表给出。干员 `tier` 取基础棋子的阶数，`charId` 只取本席 300 编队池中能在角色表核对的 ID。中途接入缺 300 时保留棋子 ID，实际干员 ID 未知。装备按拥有表中的实体关联，输出棋子 ID 和精锐。实体号、玩家身份和原始载荷不进入这些字段。

### 商店

302 阶段码 3 才展示休整货架。码 4～8 的战斗、协防和结算只给 `{state: 'closed'}`。决策阶段、缺阶段或缺可信货架时字段未知。这里的开关表示交易阶段，无法判断玩家是否折叠了面板。

`offers` 按服务端 `slot`（0～5）排列，保留空缺，不按数组位置重编号。商品含 `kind`（`char/item`）、棋子信息、标价 `price` 和冻结标记 `locked`。三张全零价按上游规则归为 `choice`。明确收到商品数为零的货架时输出 `offers: []`。资金 `money`、等级 `level` 和升级费 `upgradeCost` 取自同一段，满级升级费为 `null`。不从标价推算实际扣款，不猜刷新费、售出原因或空位商品。
