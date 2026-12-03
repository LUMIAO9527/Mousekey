# Mousekey

Trigger voice typing with a mouse button in Windows text fields. Mousekey sends the keyboard shortcut your input method uses for dictation. The default mapping is **left mouse button → right Alt**. Your input method handles recording and transcription.

**[Download for Windows x64](https://github.com/LUMIAO9527/Mousekey/releases/latest/download/Mousekey.exe)** · [Changelog](CHANGELOG.md) · [简体中文](README.md)

| Current mapping | Add a mapping | Settings |
| :---: | :---: | :---: |
| <img src="docs/images/compact.png" width="210" alt="Left mouse button highlighted beside the right Alt keycap"> | <img src="docs/images/add-mapping.png" width="210" alt="Add mapping card at the end of the deck"> | <img src="docs/images/settings.png" width="210" alt="Tray, startup, mapping and update controls in the Chinese interface"> |

## Getting started

1. Install the **.NET 10 Desktop Runtime** for Windows x64. Save `Mousekey.exe` in a writable application folder and double-click it. [Download the runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
2. Check the keycap on the first card. If your input method uses a different dictation shortcut, click the keycap and press that shortcut.
3. Focus a text field and use the mapped mouse button to trigger dictation. If you switch windows while recording, press the same button again to send the stop shortcut to the original field.

The portable release is unsigned. Windows may display an unknown-publisher warning on first launch.

## Mappings and settings

| Action | Steps |
| --- | --- |
| Add a mapping | Scroll or drag to the last card and choose **添加映射**. Record the mouse button first, then the keyboard shortcut. |
| Change a binding | Click the mouse illustration or keycap to record that part again. You can switch windows while recording. The back arrow cancels. |
| Remove a mapping | Open **··· → 编辑映射**, choose **删除** on the card, then **确认删除**. Press Esc or change cards to dismiss the confirmation. The check mark exits edit mode. |
| Open settings | Click the tray icon or run the app again. Open **···** to change tray visibility or startup at login. |

## Updates and migration

Open **··· → 版本更新** to check GitHub Releases. Choose **更新并重启** to install an available update and reopen the app. Mappings are stored in `data/settings.json` beside the executable. Keep the entire `data` folder with the app when moving it.

To migrate from HoldSpeak, close the old process and place `Mousekey.exe` beside the existing `data` folder. You can also rename the application folder to Mousekey.

Mousekey uses the Windows input monitoring and editable-field detection from the upstream project. [HoldSpeak v0.1.25](https://github.com/wantosure-cmd/HoldSpeak/tree/v0.1.25) · [MIT License](LICENSE)
