# StanPlayer

StanPlayer 是一款 Windows 本地视频播放器。它提供类似 YouTube 的播放控制，支持进度条预览、细调倍速、字幕和同目录连播。

**[下载 Windows x64 版](https://github.com/stan0930/Stanplayer/releases/latest)** · [快速上手](#快速上手) · [功能演示](#功能演示) · [快捷键](#快捷键) · [从源码构建](#从源码构建)

![StanPlayer 进度条预览与跳转演示](docs/images/seek.gif)

## 安装

打开 [GitHub Releases](https://github.com/stan0930/Stanplayer/releases/latest)，在 **Assets** 中选择适合你的版本。两个版本都自带 .NET、LibVLC 和 FFmpeg。

| 版本 | 安装和启动 |
| --- | --- |
| 安装版 `*-Setup.msi` | 双击 MSI，选择上一级目录。比如选中 `D:\Apps`，安装器会创建 `D:\Apps\StanPlayer`。安装完成后，从桌面或开始菜单打开 StanPlayer。 |
| 便携版 `*-Portable.zip` | 完整解压 ZIP，双击顶层的 `StanPlayer.exe`。移动播放器时，把旁边的 `app` 文件夹一起移动。 |

卸载安装版时，可以运行安装目录里的 `unins.exe`，也可以在 Windows 的「已安装的应用」中卸载。便携版可以直接删除解压出的文件夹。

## 快速上手

1. 把本地视频拖入窗口，或按 `Ctrl+O` 选择文件。
2. 单击画面或按 `空格` 暂停和继续。移动鼠标可以唤出底栏。
3. 将鼠标移到进度条上预览目标画面。点击进度条或拖动进度后松手即可跳转。
4. 双击画面或按 `F` 进入全屏，按 `Esc` 退出。

如果希望在资源管理器里双击视频就播放，右键视频，选择「打开方式 → 选择其他应用」，再选 StanPlayer。安装版也可以手动定位到安装目录里的 `Play.exe`，便携版则选解压后的 `StanPlayer.exe`。

## 功能演示

### 倍速调节

点击右下角齿轮，打开「播放速度」。可以选择常用预设，也可以用滑块在 **0.25×–3.00×** 之间微调。滑块松手后生效，`−` 和 `+` 每次调整 **0.05×**。

![StanPlayer 播放速度预设与细调演示](docs/images/speed.gif)

### 字幕和同目录连播

- **字幕**。点击底栏字幕图标或按 `C` 切换内嵌字幕。有多条字幕时，可以在「设置 → 字幕」中选择轨道。
- **上一集 / 下一集**。播放键两侧的按钮会按文件名的自然顺序切换同一文件夹里的视频。例如 `02.mp4` 排在 `10.mp4` 前。
- **自动播放**。打开字幕图标左侧的开关，播完会自动播放下一条，到最后一条时停止。
- **置底**。点击底栏图钉或按 `P` 切换。开启后，点击播放器露出的部分仍能操作，其他窗口继续留在前面。

![StanPlayer 切换字幕、自动播放开关及上下集演示](docs/images/playlist.gif)

## 快捷键

| 操作 | 快捷键 |
| --- | --- |
| 打开本地视频 | `Ctrl+O` |
| 播放或暂停 | `空格` / `K` |
| 后退或前进 5 秒 | `←` / `→` |
| 后退或前进 10 秒 | `J` / `L` |
| 调整音量 | `↑` / `↓` |
| 静音 | `M` |
| 切换内嵌字幕 | `C` |
| 切换置底 | `P` |
| 进入或退出全屏 | `F` |
| 退出全屏 | `Esc` |

## 从源码构建

在 Windows x64 上使用 .NET 10 SDK。在仓库根目录运行以下命令。要使用缩略图和文字字幕样式，将 `ffmpeg.exe` 放在项目根目录或系统 `PATH` 上。

```powershell
dotnet run
```

生成自带运行时的 Windows x64 构建后，可以双击 `bin/Play/Play.exe` 启动。

```powershell
dotnet publish -c Release -r win-x64 --self-contained -o bin/Play
```

### 打包发行版

需要 WiX 5.0.2 及其 UI 扩展、MinGW-w64 的 `gcc` 和 `windres`、FFmpeg，以及随分发包提供的第三方许可证和来源说明。将命令中的版本号和依赖路径改成实际值。

```powershell
wix extension add -g WixToolset.UI.wixext/5.0.2
./packaging/Build-Release.ps1 -Version 0.1.9 -FfmpegPath path/to/ffmpeg.exe -ThirdPartyPath path/to/ThirdParty
```

脚本会在 `bin/release-v0.1.9` 下生成 MSI、便携 ZIP 和 SHA-256 校验文件。
