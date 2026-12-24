ACEDive Qwen 语音服务 · Apple 芯片 Mac

模型和运行程序都在这个文件夹里，不用安装 Python、Homebrew 或其他软件，运行时不联网下载。
需要 M 系列芯片和 macOS 13.3 以上，磁盘约 2.6 GB。


首次启动

1. 双击解压，把整个文件夹移到个人文件夹（访达菜单“前往 > 个人”）。
2. 打开“终端”，输入 bash 和一个空格，把“启动语音服务.command”拖进终端窗口，按回车。

这个包没有苹果签名，直接双击下载来的文件会被系统拦截。按上面的方式启动一次后，以后双击就能启动。
如果放在“下载”“桌面”或“文稿”里，系统会询问是否允许“终端”访问，选“允许”。


连接 Windows 上的 ACEDive

服务就绪后，窗口会显示地址、模型 ID 和 API Key。在 ACEDive 的“语音设置”里：

1. 语音模型选“Qwen3-ASR · HTTP 服务”。
2. 填入窗口显示的语音模型地址、模型 ID 和语音 API Key。
3. 点“测试识别”说一句话。

两台电脑要在同一个局域网。系统询问是否允许 llama-server 接受传入连接时，选“允许”。


停止和卸载

关闭窗口或按 Control-C 停止。删除整个文件夹即卸载。
服务运行时 Mac 不会自动睡眠，屏幕可以关闭。合上笔记本的盖子仍会睡眠，服务随之断开。


网络和数据

音频和 API Key 在局域网内用普通 HTTP 传输，请只在可信的网络使用，不要把端口开放到互联网。
音频只在内存里处理，不保存。service.log 是运行记录，每次启动重写。
要更换 API Key，删除 api-key.txt 后重新启动。


组成

runtime  llama.cpp b13683，MIT 许可，https://github.com/ggml-org/llama.cpp
model    Qwen3-ASR-1.7B 的 Q8_0 量化版，Apache 2.0 许可，https://huggingface.co/ggml-org/Qwen3-ASR-1.7B-GGUF
