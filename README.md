# Play

一个采用 YouTube 播放交互的 Windows 本地视频播放器。拖入视频，或按 `Ctrl+O` 打开文件。鼠标悬停在进度条上时会显示对应画面和时间。点击或拖动进度条可以跳转。

| 操作 | 快捷键 |
| --- | --- |
| 播放或暂停 | 单击画面、`空格` 或 `K` |
| 后退或前进 5 秒 | `←` 或 `→` |
| 后退或前进 10 秒 | `J` 或 `L` |
| 调整音量 | `↑` 或 `↓` |
| 静音 | `M` |
| 全屏或退出全屏 | 双击画面或按 `F`，也可以按 `Esc` 退出 |

## 构建

使用 Windows x64 和 .NET 10 SDK。要启用缩略图，将 `ffmpeg.exe` 放在系统 `PATH` 上，或放在项目根目录，构建时会复制到程序目录。

```powershell
dotnet run
```

也可以生成可直接打开的 Windows x64 版本。

```powershell
dotnet publish -c Release -r win-x64 --self-contained -o bin/Play
```

双击 `bin/Play/Play.exe` 启动。
