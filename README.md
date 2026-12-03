# Mousekey

用鼠标按键触发语音输入。在 Windows 输入框里，Mousekey 会把你设定的鼠标键转换为输入法快捷键。默认映射为 **鼠标左键 → 右 Alt**，录音和转写由输入法完成。

**[下载 Windows x64 便携版](https://github.com/LUMIAO9527/Mousekey/releases/latest/download/Mousekey.exe)** · [版本记录](CHANGELOG.md) · [English](README.en.md)

| 当前映射 | 添加映射 | 设置 |
| :---: | :---: | :---: |
| <img src="docs/images/compact.png" width="210" alt="左键映射到右 Alt，鼠标图高亮左键"> | <img src="docs/images/add-mapping.png" width="210" alt="卡片末尾的添加映射入口"> | <img src="docs/images/settings.png" width="210" alt="托盘、自启、编辑映射和版本更新选项"> |

## 第一次使用

1. 在 Windows x64 上准备好 **.NET 10 桌面运行时**，将下载的 `Mousekey.exe` 放到常用的可写应用目录，双击启动。[下载 .NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
2. 打开面板，确认键帽上显示的是你输入法的语音快捷键。如果不同，点键帽，按一次输入法实际使用的快捷键。
3. 点进可编辑的输入框，用映射的鼠标键触发语音。若切换窗口后仍在录音，再按一次原来的鼠标键，Mousekey 会定位开始录音的输入框并发送结束快捷键。

当前 GitHub 便携版未签名。首次打开时，Windows 可能显示“发布者未知”。

## 管理映射

| 想做什么 | 在哪里操作 |
| --- | --- |
| 添加一组映射 | 在面板里滚动或横向拖到最后一张卡，点「添加映射」，先录鼠标键，再录目标快捷键。 |
| 只改一个按键 | 点已有卡片上的鼠标图或键帽重新录制。录制中可以切换窗口，点右上角返回可取消。 |
| 删除映射 | 打开「··· → 编辑映射」，在目标卡片中央点「删除」，再点「确认删除」。按 Esc 或翻页可撤回确认，点右上角的勾完成编辑。 |
| 打开设置 | 点托盘图标或再次运行程序。打开「···」可设置隐藏托盘图标或开机自启。 |

鼠标图会高亮选中的常规键或侧键，键帽会区分左右修饰键。设备上报的扩展键、媒体键和驱动功能键会显示编号或名称，悬停可查看完整识别码。不同鼠标上报相同输入代码时，共用该映射。

## 更新与迁移

- **检查更新**　打开「··· → 版本更新」。发现新版后点「更新并重启」，已有映射会保留。
- **更换目录**　映射保存在程序旁的 `data/settings.json`。移动程序时，把整个 `data` 文件夹一并带走。
- **从 HoldSpeak 迁移**　先退出旧程序，把 `Mousekey.exe` 放在原有 `data` 文件夹旁，再启动。原程序目录也可改名为 Mousekey。旧配置中同一按键有多条映射时，沿用排在前面的快捷键；首次保存会备份为 `data/settings.before-button-mapping.json`。

## 构建与验证

在仓库根目录使用 .NET 10 SDK 构建 Windows x64 便携版并运行核心回归：

```powershell
dotnet publish src/Mousekey.Compact -c Release -r win-x64 -p:PublishSingleFile=true --self-contained false
dotnet run --project tests/Mousekey.Core.Tests -c Release
```

Windows 测试入口 `tests/Mousekey.Windows.Tests` 支持 `--compact`、`--interactive-mouse` 和 `--updates`。

Mousekey 的 Windows 输入监听与输入框探测实现源自 [HoldSpeak v0.1.25](https://github.com/wantosure-cmd/HoldSpeak/tree/v0.1.25)，采用 [MIT 许可](LICENSE)。
