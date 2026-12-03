# Mousekey

Trigger voice typing in Windows text fields with a mouse button. The default mapping is **left mouse button → right Alt**.

**[Download for Windows x64](https://github.com/LUMIAO9527/Mousekey/releases/latest/download/Mousekey.exe)** · [Changelog](CHANGELOG.md) · [简体中文](README.md)

| Current mapping | Add a mapping | Settings |
| :---: | :---: | :---: |
| <img src="docs/images/compact.png" width="210" alt="Left mouse button highlighted beside the right Alt keycap"> | <img src="docs/images/add-mapping.png" width="210" alt="Add mapping card at the end of the deck"> | <img src="docs/images/settings.png" width="210" alt="Tray, startup, mapping and update controls in the Chinese interface"> |

## Getting started

1. Install the [.NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0). Save `Mousekey.exe` in a writable folder and double-click it.
2. If your input method uses a shortcut other than right Alt, click the keycap and press your dictation shortcut.
3. Press the mapped mouse button in a text field to start dictation. You can use the same button to stop recording after switching windows.

## Mappings and settings

| Action | Where to find it |
| --- | --- |
| Add a mapping | Scroll to the last card, choose **添加映射**, then record the mouse button followed by the shortcut. |
| Change a mapping | Click the mouse illustration or keycap to record a new binding. The back arrow cancels. |
| Delete a mapping | Open **··· → 编辑映射**. On the card, click **删除**, then **确认删除**. |
| Tray and startup | Click the tray icon to open the panel. Open **···** to change tray visibility or startup at login. |
| Update | Open **··· → 版本更新**. When an update is available, click **更新并重启**. |

Mappings are stored in `data/settings.json` beside the executable. Move the `data` folder with Mousekey when changing directories.

[MIT License](LICENSE) · [Attribution](ATTRIBUTION.md)
