# Mousekey

![Mousekey 映射卡片](docs/images/compact.png)

Mousekey 是一款 Windows 语音输入辅助工具。默认在输入框里长按鼠标左键触发键盘右 Alt，也可以录制输入法的其他语音快捷键。

## 使用

从 GitHub 下载 Mousekey.exe，放到常用的应用目录后双击打开。需要 Windows x64 和 .NET 10 桌面运行时。 [下载 Windows 便携版](https://github.com/LUMIAO9527/Mousekey/releases/latest/download/Mousekey.exe)

从 HoldSpeak 迁移时，先结束旧进程，将 Mousekey.exe 放在原来程序的 `data` 文件夹旁，再双击启动。也可以将原来的 HoldSpeak 文件夹更名为 Mousekey。之后可在应用内更新。

- 在首页滚动或横向拖动中间的映射卡，最后一张是「添加映射」。点这张卡，在鼠标上做一次想绑定的操作，再按目标快捷键。同一颗键可以分别录一张点按卡和一张长按卡。
- 点已有卡片上的鼠标或键盘可重录，打开右上角「···」，点「编辑映射」回到卡片，在卡片中央点「删除」，按钮变为「确认删除」，再点一次移除该映射。按 Esc 或翻页可撤回确认。右上角的勾可完成编辑。设置随相同的输入代码在鼠标间共用。可以录制常规鼠标键、设备上报的扩展按钮、媒体键以及驱动输出的功能键。
- 卡片左边的键帽显示快捷键，右边显示绑定的鼠标手势。较长的组合键使用整行，鼠标手势显示在下方。
- 在输入框中触发语音。若切换窗口后输入法仍在录音，再点一次原鼠标键，Mousekey 会定位开始录音的输入框，再发送结束快捷键。转写和文字提交由输入法完成。

点击托盘图标，设置窗在图标旁展开，点击窗外收起。再次运行程序也可打开设置。在设置页可隐藏托盘图标，或开启登录后自动启动。

打开「··· → 版本更新」可检查 GitHub 正式版。发现新版后点「更新并重启」。映射保存在程序旁的 `data/settings.json`，更新后会继续使用。手动搬迁程序时，把 `data` 目录一并带走。

## 构建与验证

便携版入口是 `src/Mousekey.Compact/Mousekey.Compact.csproj`。运行 `dotnet publish` 时指定 `-c Release -r win-x64 -p:PublishSingleFile=true -p:SelfContained=false -p:PublishSelfContained=false`。核心回归位于 `tests/Mousekey.Core.Tests`。Windows 测试入口 `tests/Mousekey.Windows.Tests` 支持 `--compact`、`--interactive-mouse` 和 `--updates`。

基于 [HoldSpeak v0.1.25](https://github.com/wantosure-cmd/HoldSpeak/tree/v0.1.25) 的 Windows 输入监听与输入框探测实现，采用 [MIT 许可](LICENSE)。
