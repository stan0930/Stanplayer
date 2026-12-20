# StanPlayer

一个采用 YouTube 播放交互的 Windows 本地视频播放器。拖入视频，或按 `Ctrl+O` 打开文件。鼠标悬停在进度条上时会显示对应画面和时间。点击或拖动进度条可以跳转。

| 操作 | 快捷键 |
| --- | --- |
| 播放或暂停 | 单击画面、`空格` 或 `K` |
| 后退或前进 5 秒 | `←` 或 `→` |
| 后退或前进 10 秒 | `J` 或 `L` |
| 调整音量 | `↑` 或 `↓` |
| 切换置底 | `P` 或底栏图钉 |
| 静音 | `M` |
| 切换内嵌字幕 | `C` 或字幕按钮 |
| 全屏或退出全屏 | 双击画面或按 `F`，也可以按 `Esc` 退出 |

鼠标移到扬声器上可调音量。齿轮菜单可选择倍速和文件里的字幕轨道。内嵌文字字幕使用白字和半透明黑底，图片字幕沿用视频里的样式。开启底栏的自动播放后，会按文件名的自然顺序播放同一文件夹里的下一条视频，播到最后一条时停止。

播放键两侧的按钮可按文件名顺序播放同一文件夹中的上一个或下一个视频。开启置底后，鼠标仍可操作播放器露出的部分。

拖动深色标题栏可移动窗口，拖动边缘或角落可调整大小。

## 下载

在 [GitHub Releases](https://github.com/stan0930/Stanplayer/releases/latest) 下载 Windows x64 安装包或便携 ZIP。安装时选择上一级目录，安装器会自动创建 StanPlayer 文件夹。安装后从桌面或开始菜单打开。双击安装目录中的 `unins.exe` 可卸载。使用便携版时，解压整个 ZIP，双击顶层的 `StanPlayer.exe`。

## 构建

使用 Windows x64 和 .NET 10 SDK。要启用缩略图和文字字幕样式，将 `ffmpeg.exe` 放在系统 `PATH` 上，或放在项目根目录，构建时会复制到程序目录。

```powershell
dotnet run
```

也可以生成可直接打开的 Windows x64 版本。

```powershell
dotnet publish -c Release -r win-x64 --self-contained -o bin/Play
```

双击 `bin/Play/Play.exe` 启动。

### 打包发行版

在项目目录运行下列命令。打包需要 .NET 10 SDK、WiX 5.0.2 及其 UI 扩展、MinGW-w64 的 `gcc` 和 `windres`、FFmpeg 及随分发包提供的第三方许可证和来源说明。

```powershell
wix extension add -g WixToolset.UI.wixext/5.0.2
./packaging/Build-Release.ps1 -Version 0.1.1 -FfmpegPath path/to/ffmpeg.exe -ThirdPartyPath path/to/ThirdParty
```

安装包、便携 ZIP 和 SHA-256 校验文件会写入 `bin/release-v0.1.1`。
