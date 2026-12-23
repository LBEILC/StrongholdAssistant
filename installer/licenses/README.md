# Windows 发行包的源码与第三方声明

StrongholdAssistant 组合软件采用 **GPL-3.0-only**，在适用法律允许的范围内不提供担保。根目录 `LICENSE` 是 GPL 第 3 版全文。`NOTICE` 保留历史贡献、上游声明和标准 Apache-2.0 全文，`LICENSE.upstream` 保留原上游许可。游戏美术、数据、模型、字体和图标的来源与权利归属见根目录 `ASSETS.md`。

## 获取对应源码

正式发行的安装包、免安装版和增量更新共用目标版本的源码。在 [Releases](https://github.com/LBEILC/StrongholdAssistant/releases) 找到文件名所示的目标标签 `vX.Y.Z`，免费下载 **Source code (zip)**。包内 `app/licenses/SOURCE.txt` 列出该标签的链接。修改和构建请参阅同一标签下的 `README.md`、`src/`、`scripts/package.ps1` 和 `installer/`。重新分发修改版时应同时提供与修改版匹配的源码和构建脚本。

源码树 `src/replay/vendor/arknights-live/` 下的每个模块均保留 **GPL-3.0-or-later** 许可。文件名与 [Arknights Live v0.2.8 的 src/engine/](https://github.com/c-x-b/arknights-live/tree/63375f884d2e2caddcffd923b1934e25c8174cbe/src/engine) 一一对应，未改动。将文件名接在 `src/engine/` 后，按该路径查询 `src/replay/upstream.json` 的 `files` 即可核对原始字节的 SHA-256。`vendored` 只适用于这些源码，清单中的数据和测试录像只记录校验值。

## 桌面程序依赖

下表中的许可文件路径相对于安装目录或免安装目录的 `app/licenses/`。宿主的托管依赖及版本可查 `app/StrongholdAssistant.deps.json`，命令行工具可查 `app/sa.deps.json`。各组件保留其原许可。

| 组件 | 许可、源码和随包文件 |
| --- | --- |
| .NET 8、Windows Desktop、System.Numerics.Tensors、CommunityToolkit.Mvvm | MIT。见 `Microsoft.NETCore.App.Runtime.win-x64/`、`Microsoft.WindowsDesktop.App.Runtime.win-x64/`、`System.Numerics.Tensors/`、`CommunityToolkit.Mvvm/` 中的原许可和各包提供的第三方声明。 |
| Microsoft.Web.WebView2 1.0.4314.35 | SDK 程序集和加载器采用包内 BSD 三条款，见 `Microsoft.Web.WebView2/LICENSE.txt`、`NOTICE.txt`。另行安装的 [Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) 适用 Microsoft 自身条款，不在包内。 |
| MaaFramework 及 C# 绑定 | **LGPL-3.0-only**，见根目录 `LICENSE` 和 `LGPL-3.0.txt`。可下载 [C# 绑定 5.8.0](https://github.com/MaaXYZ/MaaFramework.Binding.CSharp/tree/41f49adb4a373e77af586b8bfc33c4316ea1da1f)、[原生库和插件 5.8.1](https://github.com/MaaXYZ/MaaFramework/tree/716ebcf9801191829aa091b7f1bed4db37f29c33) 和 [MaaDeps 构建脚本与补丁](https://github.com/MaaXYZ/MaaDeps/tree/d40badfbf14e520ab7b56cd94511c4c06ec54d10)。 |
| Microsoft.ML.OnnxRuntime 和 Managed 1.22.1 | [ONNX Runtime](https://github.com/microsoft/onnxruntime/tree/89746dc19a0a1ae59ebf4b16df9acab8f99f3925)，MIT。见 `Microsoft.ML.OnnxRuntime/LICENSE` 和 `ThirdPartyNotices.txt`。模型的授权单独列在 `ASSETS.md`。 |
| OpenCvSharp4 和 runtime.win 4.11.0.20250507 | [OpenCvSharp](https://github.com/shimat/opencvsharp/tree/4.11.0.20250507) 与 [OpenCV 4.11](https://github.com/opencv/opencv/tree/4.11.0) 均为 Apache-2.0。发行脚本排除了 `opencv_videoio_ffmpeg*.dll`。 |
| 界面代码 | Svelte 和 clsx 采用 MIT，见 `svelte.txt`、`clsx.txt`。单独嵌入的图标见 `RemixIcon.txt`。Fusion Pixel 的 OFL 1.1 与原始字库许可在 `ui/licenses/fusion-pixel/`。 |
| Visual C++ 运行库 | `app/runtimes/win-x64/native/` 中的 `msvcp140*.dll`、`vcruntime140*.dll` 和 `concrt140.dll` 受 [Microsoft Visual Studio 再分发条款](https://learn.microsoft.com/cpp/windows/redistributing-visual-cpp-files)约束。 |
| 安装器 | 使用 Inno Setup 6.4.3，见 `LICENSE.InnoSetup.txt`。简体中文翻译署名见源码 `installer/ChineseSimplified.isl`。 |

MaaFramework 采用动态链接。退出助手后可在 `app/` 替换绑定，在 `app/runtimes/win-x64/native/` 替换原生库，在 `app/plugins/` 替换插件。可使用接口兼容的修改版，并可为调试这些修改进行逆向工程。发行包不包含还原依赖时取到的 Maa.AgentBinary 工具。

## MaaFramework 运行时带入的其他组件

下列文件位于 `app/runtimes/win-x64/native/`，其条款与 MaaFramework 自身的 LGPL 分开。

| 文件 | 来源和条款 |
| --- | --- |
| `onnxruntime_maa.dll` | [ONNX Runtime 1.19.2](https://github.com/microsoft/onnxruntime/tree/v1.19.2)，MaaDeps 补丁版。MIT 正文与 `Microsoft.ML.OnnxRuntime/LICENSE` 相同，另见 `onnxruntime_maa/ThirdPartyNotices.txt`。 |
| `opencv_world4_maa.dll`、`fastdeploy_ppocr_maa.dll` | [OpenCV 4.12](https://github.com/opencv/opencv/tree/4.12.0) 与 [MaaXYZ/FastDeploy](https://github.com/MaaXYZ/FastDeploy/tree/04d5e29954cf55a4c5eefee973762b4b069e6304)，Apache-2.0。 |
| `ViGEmClient.dll` | [ViGEmClient](https://github.com/nefarius/ViGEmClient) 经 [vgamepad 0.1.0](https://pypi.org/project/vgamepad/0.1.0/) 提供。MIT 声明见 `ViGEmClient.txt` 和 `vgamepad.txt`。 |
| `DirectML.dll` | [Microsoft.AI.DirectML 1.15.4](https://www.nuget.org/packages/Microsoft.AI.DirectML/1.15.4) 的 Windows x64 组件，适用 Microsoft DirectML 软件许可条款。见 `DirectML/LICENSE.txt` 和 `DirectML/ThirdPartyNotices.txt`。 |
