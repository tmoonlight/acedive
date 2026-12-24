# ACEDive

用文字或语音控制 Windows 桌面。你可以让 ACEDive 指出下一步该点哪里，在屏幕上圈画并写下说明，或直接操作应用。支持独立运行，也可以作为 [ACECode](https://github.com/tmoonlight/acecode) 插件使用。

**[下载 Windows 版](https://github.com/tmoonlight/acedive/releases/latest)** · [更新日志](CHANGELOG.md) · [MIT 许可证](LICENSE)

| “指出导出报表的按钮” | “用红圈和箭头标出导出入口” |
| --- | --- |
| ![蓝色箭头指向演示窗口中的导出报表按钮](docs/live-guide.png) | ![红圈、箭头和文字标出了导出位置](docs/live-annotations.png) |

## 快速开始

1. 从 Releases 下载文件名以 `-win.zip` 结尾的安装包。Windows 8 及更高版本可以直接运行，Windows 7 SP1 需先安装 .NET Framework 4.5 或任一更高的 4.x 版本。32 位和 64 位系统通用，见[系统支持](#系统支持)。
2. **独立运行**时解压整个 ZIP，打开 `bin/ACEDive.exe`。**作为插件**使用时，在 ACECode 的“插件 → 添加插件”中选择原始 ZIP，再点“打开 ACEDive”。
3. 右键输入框，选择“预览标注”即可离线体验。要执行任务，先[配置视觉模型](#视觉模型)，再输入任务并按 Enter。语音输入还需[配置语音环境](#语音设置)。

> 提交任务后，ACEDive 会把鼠标所在屏幕的**整屏截图**发给所选模型，并默认连续执行操作。请先移开敏感窗口。只想查看提示时，右键选择“仅指路”。按 **Ctrl+Alt+F8** 可停止任务。

## 视觉模型

默认模型为 `gpt-6.1-terra`。也可以选用支持图像输入的 OpenAI 兼容模型。安装包不含模型权重或 API Key。

- **用账号里的模型**　右键输入框选择“登录 ACECode 账号”，或在插件设置中点同名按钮，在浏览器里确认授权。之后右键“模型”会列出账号里能看图的模型，费用从账户余额扣除。ACEDive 是单独的登录设备，与 ACECode 互不影响，在用户中心的登录设备里同样显示为 ACECode Desktop。登录凭证用 Windows 当前用户加密，存放在 `%LOCALAPPDATA%\ACEDive\account.dat`，独立运行和插件共用。
- 自定义地址留空时使用 ACECode 已保存的 OpenAI 兼容连接。6.1 Terra 优先使用同名配置或同 ID 条目，也可复用唯一的 ACEModel Terra Responses 连接，请求的模型 ID 固定为 `gpt-6.1-terra`。响应的模型版本不匹配时停止。不会改 ACECode 默认模型。
- 自定义接口在 ACECode 插件设置中填写模型 ID、接口地址、协议 `responses` 或 `chat_completions` 及独立 API Key。支持 HTTPS 以及本机和内网 IPv4 HTTP 地址。明文 HTTP 可能暴露凭据和截图。普通 API Key 和免密端点均可用，不处理第三方登录续签。
- 插件默认提示词与本机右键设置中的提示词依次追加，默认均为空。独立运行也可由父进程注入环境变量 `ACECODE_PLUGIN_OPTION_MODEL`、`ACECODE_PLUGIN_OPTION_ENDPOINT`、`ACECODE_PLUGIN_OPTION_PROTOCOL`、`ACECODE_PLUGIN_OPTION_APIKEY` 和 `ACECODE_PLUGIN_OPTION_INSTRUCTIONS`。变更后重新启动，必要时重连 acedive:desktop。

独立运行时，可在解压目录用 PowerShell 7.1 或更高版本启动。请将示例地址和模型 ID 换成服务商提供的值，按提示输入该服务的专用密钥。免密服务直接按回车。

```powershell
$env:ACECODE_PLUGIN_OPTION_ENDPOINT = "https://example.invalid/v1"
$env:ACECODE_PLUGIN_OPTION_MODEL = "your-vision-model"
$env:ACECODE_PLUGIN_OPTION_PROTOCOL = "chat_completions"
$env:ACECODE_PLUGIN_OPTION_APIKEY = Read-Host "API Key" -MaskInput
./bin/ACEDive.exe
Remove-Item Env:ACECODE_PLUGIN_OPTION_APIKEY -ErrorAction SilentlyContinue
```

在 ACECode 中输入 `/acedive:guide 任务` 可以通过 MCP 打开草稿，按回车执行。`start`、`status` 和 `stop` 仅管理各自的 MCP 进程。

## 使用

- **输入**　打开即能打字。空白时右侧是麦克风，打字后变成发送键。任务进行中点方块或按 Esc 停止。快捷键 Ctrl+Alt+Space 可唤起或收起输入框，Ctrl+Alt+F8 停止任务。快捷键被其他应用占用时仍可点击操作。
- **移动**　鼠标移到输入框或语音状态条的圆角边框，整圈变蓝后按住左键拖动。语音图标也可以直接拖动。
- **操作**　例如“打开计算器，算一下 42 乘 7”。ACEDive 按当前画面分步执行，每次重看结果后继续，直到完成、用户接管、出现错误或达到 20 次模型请求。普通动作不逐步确认。能预先确定的几步会在一次请求里连续执行。每一步发出前只核对落点附近的画面，别处的视频和动画不影响操作。目标变化、应用弹出新窗口或焦点移动时自动重新看屏，连续重试两次仍不稳定就暂停，按回车可以继续。当前支持单击、双击、右键、滚轮、文本输入、常用按键和组合键，以及等待加载。
- **回复**　AI 的回答、任务结果和提问写在桌面上，点击会穿过文字。显示时长随字数变化，按 Esc 收起。直接打字或说话就能接着回答，最近三轮对话会一起发给模型。
- **指针**　操作时，带 ACEDive 图标的蓝色箭头会移到下一步的位置，点击时有一圈涟漪。操作期间系统箭头收起，屏幕上只有这一个指针。它不挡点击。你一动鼠标，系统箭头立刻回来；任务结束后它消失，系统鼠标回到原处。需要 Windows 10 2004 或更高版本。
- **指路**　例如“指出筛选入口”。标记可点穿。在指示区域按下再松开鼠标左键后可以自动跟进，或聚焦输入框按回车继续。
- **画图**　例如“圈出本月销售额，画箭头指向它，在右上角写出总额，显示 20 秒”。支持多处文字、直线、箭头、折线、矩形和椭圆，单次最多 24 个对象，显示 1 至 180 秒。右键选择“预览标注”可离线试用。
- **语音**　点一次麦克风，等图标下出现 Listening 就可以连续下指令。Silero VAD 检出约 480 毫秒停顿后，语音服务转写整句并直接执行。执行时图标亮起，开始说下一句会打断当前任务。完成后在胶囊内短暂显示任务结果，期间可以继续说下一句。点方块、按 Esc 或 Ctrl+Alt+F8 结束。加载时可以再点一次或直接打字取消。
- **设置**　右键输入框或按 Ctrl+,。可切换模型、编辑自定义提示词、选择“仅指路”或关闭 ACEDive。自定义提示词默认空白，Enter 保存，Shift+Enter 换行。独立运行时偏好位于 `%LOCALAPPDATA%\ACEDive\preferences.json`。插件模式使用插件数据目录。

## 语音设置

打开 ACECode 中 ACEDive 插件的“语音设置”，或右键浮窗选择“语音设置”。两个入口共用 `%LOCALAPPDATA%\ACEDive\speech.json`。选择后立即保存，地址和密钥在失焦或按 Enter 时保存。设置在下一次打开麦克风时生效。从正在听写的浮窗打开设置会先暂停听写，关闭设置后恢复。

- **录音设备**　初始跟随系统默认录音设备。轻声说话时，ACEDive 自动提高检测和转写的音频电平，系统音量保持原值。指定设备后按端点 ID 选择，设备不可用时需重新选择。
- **语音模型**　可选 Qwen3-ASR 本机进程、Qwen3-ASR HTTP 服务、WhisperLocal 或兼容接口。保留升级前的选择。本机进程在启用听写时加载模型，停止时释放显存。
- **识别语言**　默认中文。可以选择英文或自动识别。
- **语音模型地址**　HTTP 模式可填服务根地址、`/v1` 或完整的 `/v1/audio/transcriptions`。Qwen 与 Whisper 的地址和密钥分别保存，手动更换服务地址后重新填写对应密钥。Qwen 可以填写服务提供的模型 ID。Whisper 的请求模型名为 `whisper-1`。
- **测试识别**　点一次开始说话，查看麦克风原始音量和识别结果。点“停止测试”结束。测试不截图、不调用视觉模型、不执行任务。若音量条一直不动，先切换录音设备。

听写胶囊左侧的蓝色音量条显示原始输入。持续静音会提示切换设备。有声音但没检测到人声时，先到“测试识别”检查麦克风。录音设备的系统默认选项可能和通话软件选用的设备不同。

### Qwen HTTP 服务

在“语音设置”中选择“Qwen3-ASR · HTTP 服务”。自带服务使用 `http://127.0.0.1:8766/v1/audio/transcriptions` 和 `Qwen/Qwen3-ASR-1.7B`。点击“启动本机服务”可提前加载，首次开始听写也会按需启动。关闭听写后服务继续驻留，在相同页面点“停止本机服务”释放模型。该服务随包提供，只需要下方的本机模型环境，默认只监听本机，无需 API Key。启动不会自动开麦。

已有其他 Qwen 服务时，填入它的转写地址、模型 ID 和可选的语音 API Key。使用 OpenAI 兼容表单，发送 WAV 文件、模型名、语言和 JSON 响应格式，从 `text` 读取转写结果。清空地址恢复本机服务。仅本机默认地址会触发内置服务的启动。

浏览器可以打开 [语音服务状态](http://127.0.0.1:8766/) 或直接打开转写地址。状态页每 3 秒刷新，显示服务启动以来收到的有效音频段数、返回非空文字的次数和最近转写时间。统计信息仅存在内存中，服务重启后清零。页面不获取麦克风权限，也不显示转写内容。

持续显示 Listening 时查看音量条。没有电平变化时检查录音设备；有变化但“收到音频”没有增加时，表示该段声音没有送达转写接口；收到音频且“转出文字”增加时，说明语音服务已产出文字。任务执行结果以浮窗反馈为准。

本机服务提供 `GET /health`、`GET /v1/models` 和 `POST /v1/audio/transcriptions`。转写接收 16 kHz 单声道 PCM16 WAV，最长一分钟，字段名为 `file`。同时只处理一句，忙时返回 429。服务没有外部推理回退。

Qwen 本机进程和自带 HTTP 服务无需运行 Whisper 网关。选择 WhisperLocal 时请先启动本机网关。所有模式均使用 `%LOCALAPPDATA%\WhisperLocal` 的 `config.json`、`vad_path` 和 `bin` 下的运行库做本地 Silero 断句，已在 whisper.cpp v1.9.1、Silero v6.2.0 和 large-v3-turbo-q5_0 上验证。自定义转写不依赖本地网关在线。

只在主动听写与测试识别时采集音频。选择 HTTP 转写时，分出的语音片段会发往当前选择的地址。仅 WhisperLocal 原本机网关使用 WhisperLocal 的 `api-key.txt`，不使用代理或跟随重定向。网关可能在处理时暂存音频。ACEDive 不保存录音文件，插件包不含模型和密钥。持续约一分钟未断句的语音会整段丢弃。

### 本机 Qwen 环境

插件 ZIP 不含权重、Python 或 CUDA 库。同一 Windows 用户下的独立程序和插件共用 `%LOCALAPPDATA%\ACEDive\Qwen3-ASR`，升级可复用现有环境。

- `Qwen3-ASR-1.7B\` 存放 [官方模型](https://huggingface.co/Qwen/Qwen3-ASR-1.7B) 的两个 safetensors 分片、索引、配置和分词器文件。
- `venv\Scripts\python.exe` 使用独立 Python 3.11 环境。验证版本为 PyTorch 2.8.0+cu128、[qwen-asr](https://github.com/QwenLM/Qwen3-ASR) 0.0.6、Transformers 4.57.6 和 Accelerate 1.12.0。使用支持 BF16 的 NVIDIA CUDA 设备，模型离线加载。
- 麦克风输入、Silero 检测与音量补偿沿用同一路径。Qwen 加载或推理失败会返回错误，语音不会自动转到另一家服务。

## 截图与控制范围

打开输入框、MCP 草稿、待命听写和预览标注不会发送截图。提交文字或收到完整听写后，任务和**鼠标所在整块屏幕的可见内容**会发给配置的模型，包括其他应用的可见内容。每个任务固定使用提交时的显示器。截图时浮窗保持可见，采集画面排除浮窗。系统不支持排除时，仅在内存图像中遮住浮窗所在区域。每次发送最新一张最长边 1440 像素以内的 PNG 、最近 16 条步骤摘要，以及十分钟内最近三轮对话。桌面上的回复不会出现在截图里。插件不把图像写入文件或返回给 MCP。`%LOCALAPPDATA%\ACEDive\timing.log` 记录每次请求的耗时、模型 ID 和动作种类，用于排查快慢，不含任务、文字、坐标和窗口标题。语音转写结果以文字交给视觉模型。

程序在输入前复核目标位置、落点附近的画面、前台窗口、输入焦点和用户操作。任务执行中移动鼠标或按键会让出控制并结束任务，仅指路时不受影响。请在清晰可见的桌面使用。切换显示器、远程桌面、权限级别更高的应用和部分硬件加速窗口可能影响识别。停止会取消后续动作，已发送的输入无法撤回。

## 系统支持

程序按 .NET Framework 4.5 编译，不附带第三方库，也不需要另装 .NET 运行时。4.5 到 4.8.1 之间装了哪个都能用。目前在 Windows 11 和 .NET Framework 4.8.1 上实际验证，包括 32 位进程。更早的系统按公开接口的差异做了处理，还没有逐一实测。

| 功能 | 需要 |
| --- | --- |
| 输入、点击、指路、画图、账号登录 | Windows 7 SP1 或更高 |
| 截图时完全排除 ACEDive 自己的窗口，操作时显示蓝色指针 | Windows 10 2004 或更高。更早的系统在截图里用灰块盖住自己的窗口，不显示指针 |
| 每块屏幕按各自的缩放显示 | Windows 10 1607 和 .NET Framework 4.6.2 或更高。更早时跟随主屏缩放，点击位置不受影响 |
| 语音听写 | 64 位 Windows，以及 WhisperLocal 提供的 Silero 库 |

## 构建与离线测试

在 Windows 上安装 PowerShell 7 和 .NET 8 SDK，进入源码目录执行以下命令。首次构建会从 nuget.org 取微软的 .NET Framework 4.5 参考程序集，只在编译时使用。

```powershell
./build.ps1
dotnet run --project tests -c Release
./tests/package.ps1
```

窗口测试会弹出测试窗口并占用键盘焦点，需要在有画面的桌面上运行，远程桌面最小化时截屏会失败。

```powershell
./tests/bin/Release/ACEDive.Tests.exe .artifacts/ui
./tests/bin/Release/ACEDive.Tests.exe .artifacts/ui --settings
./tests/bin/Release/ACEDive.Tests.exe .artifacts/ui --focus
```

安装包生成在 `dist/ACEDive-<版本>-win.zip`。版本取自 `Directory.Build.props`，构建时会校验插件清单和每个程序的版本。

以上测试使用模拟视觉响应和随机回环端口上的模拟识别器，不需要模型密钥。安装 Python 后还可以运行 `python -I -S tests/worker_protocol.py` 验证语音进程通信。

图标源文件为 `art/ACEDive.svg`。仓库已包含 PNG 和 ICO，如需重绘，可在装有 sharp 的环境运行 `node art/render.cjs`。
