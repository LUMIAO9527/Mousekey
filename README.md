# Mousekey

用鼠标按键触发 Windows 输入法的语音快捷键。默认映射为 **鼠标左键 → 右 Alt**。

**[下载 Windows x64 便携版](https://github.com/LUMIAO9527/Mousekey/releases/latest/download/Mousekey.exe)** · [版本记录](CHANGELOG.md) · [English](README.en.md)

| 当前映射 | 添加映射 | 设置 |
| :---: | :---: | :---: |
| <img src="docs/images/compact.png" width="210" alt="左键映射到右 Alt，鼠标图高亮左键"> | <img src="docs/images/add-mapping.png" width="210" alt="卡片末尾的添加映射入口"> | <img src="docs/images/settings.png" width="210" alt="托盘、自启、编辑映射和版本更新选项"> |

## 使用

1. 安装 [.NET 10 桌面运行时（x64）](https://dotnet.microsoft.com/download/dotnet/10.0)，将 `Mousekey.exe` 放进可写目录，双击启动。
2. 如果输入法使用其他语音快捷键，点卡片上的键帽，按下对应的快捷键。
3. 在输入框中按映射的鼠标键开始语音输入。录音期间切换窗口后，仍可用同一个键结束录音。

## 映射与设置

| 操作 | 方法 |
| --- | --- |
| 添加映射 | 滑到最后一张卡，点「添加映射」，依次录入鼠标键和快捷键。 |
| 修改映射 | 点卡片上的鼠标图或键帽重新录制，点右上角返回可取消。 |
| 删除映射 | 在「··· → 编辑映射」中点「删除」，再点「确认删除」。 |
| 托盘与自启 | 点托盘图标打开面板，在「···」中设置托盘图标和开机自启。 |
| 更新 | 打开「··· → 版本更新」，有新版时点「更新并重启」。 |

映射保存在程序旁的 `data/settings.json`。移动 Mousekey 时，把 `data` 文件夹一起移动。

<details>
<summary>从源码构建与测试（.NET 10 SDK）</summary>

```powershell
dotnet publish src/Mousekey.Compact -c Release -r win-x64 -p:PublishSingleFile=true --self-contained false
dotnet run --project tests/Mousekey.Core.Tests -c Release
```

</details>

[MIT 许可](LICENSE) · [代码来源与署名](ATTRIBUTION.md)
