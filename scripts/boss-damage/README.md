# 首领战伤害统计实验

默认构建不编译统计进程的启动代码，也不显示入口。这里的实验只支持 Windows 原生 PC 客户端，需要单独构建宿主和统计组件。助手不会下载组件或安装驱动。为避免把管理员权限传给外置组件，需以普通用户启动助手，且当前用户须有使用 Npcap 的权限。

## 行为与限制

- 在「本局 → 实战伤害」点「开启」，再确认原生弹窗。仅当次有效。切换页签后仍会继续，回到「本局」点「停止」会清空统计。刷新主页面或退出也会停止。无游戏模式、开发服务器和其他 WebView 无权启动。
- 依赖本机已经可用的 Npcap。仅接受当前 Windows 会话里唯一的 `Arknights.exe`，按进程筛选已建立的 IPv4 TCP 连接，远端端口范围沿用 PRTS 的候选规则。为每组本地地址、端口和远端地址、端口设置双向过滤，读取后再次核对。筛选或驱动失败即停止，不回退到整张网卡，也不支持模拟器。
- 连接识别依赖进程名、端口和定期刷新的系统连接表。中途接入、重连、漏帧、协议变化都可能导致缺失或无法统计。运行时不写原始包，不上传数据，不读取游戏内存，不注入、不解密。宿主通过标准管道取回状态和伤害摘要，不返回原始包、账号、昵称或地址，不接入本地 HTTP 服务。
- 仅列首领回合，普通波次无明细。四席占比以已报席位合计为分母。干员占比以当前筛选下的干员明细合计为分母。两种来源可能覆盖范围不同，不做相加或补差。缺失和零分母显示「—」，实际零值保留。推断的回合单独标记。
- 仅经离线合成数据验证。未验证实际驱动权限、游戏版本兼容性和实战读数。

## 离线准备和测试

使用 [PRTS Stronghold v3.2.5 的源代码 ZIP](https://github.com/Tenkinoko-Hen/prts-stronghold/archive/refs/tags/v3.2.5.zip)，将其放在仓库外。以下命令从仓库根目录运行，假设 ZIP 位于仓库上一级。测试不需要 Npcap、游戏或管理员权限。已用 Python 3.14、Node 24 验证。

```powershell
node --experimental-strip-types --test src/ui/tests/boss-damage.mjs
$archive = (Resolve-Path ../prts-stronghold-3.2.5.zip).Path
Push-Location scripts/boss-damage
python -I -B -S prepare.py $archive
python -I -B -S out/src/meter.py --check
python -I -B -S test_meter.py
Pop-Location
```

`prepare.py` 逐一验证白名单文件的 SHA-256，仅准备协议分析、伤害聚合、相关目录数据和这里的本机适配器。没有引入 PRTS 的攻略、界面、内存读取模块或混合来源协调器。输出在被 Git 忽略的 `out/`。

## 可选构建

在装有 PyInstaller 的 Python 环境中继续运行。已测试 PyInstaller 6.19.0。生成目录包含解释器和所需数据，运行时不搜索系统 Python。

```powershell
Push-Location scripts/boss-damage
python -m PyInstaller --onedir --console --name BossMeter --specpath out --workpath out/build --distpath out/dist --paths out/src --add-data "src/prts_battle_core/*.json:prts_battle_core" --add-data "src/LICENSE-PRTS.txt:." out/src/meter.py
./out/dist/BossMeter/BossMeter.exe --check
Pop-Location
npm --prefix src/ui ci
npm --prefix src/ui run build
dotnet build src/StrongholdAssistant.Host -c Release -p:EnableBossMeter=true
```

将 `scripts/boss-damage/out/dist/BossMeter` 整个目录复制到上述构建的宿主可执行文件旁，保留 `BossMeter/BossMeter.exe`、`_internal` 和许可证的相对结构。仅使用自己构建或已核实来源的组件。此实验未接入发布和自动更新流程。

## 来源

[Tenkinoko-Hen/prts-stronghold v3.2.5](https://github.com/Tenkinoko-Hen/prts-stronghold/tree/v3.2.5/electron/prts_battle_core) 使用 MIT 许可证，见 [LICENSE-PRTS.txt](LICENSE-PRTS.txt)。`windows_capture.py`、`npcap_input.py` 和测试帧辅助函数基于该版本裁剪，增加了进程、连接与过滤限制。
