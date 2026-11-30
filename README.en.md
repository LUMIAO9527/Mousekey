# Mousekey

Mousekey is a compact Windows tray app that maps mouse buttons in editable fields to dictation shortcuts. By default the left mouse button maps to right Alt. [简体中文](README.md)

![Mousekey mapping card](docs/images/compact.png)

## Getting started

Download Mousekey.exe on a 64-bit Windows PC with the .NET 10 Desktop Runtime, then double-click the executable. [Download the Windows portable app](https://github.com/LUMIAO9527/Mousekey/releases/latest/download/Mousekey.exe)

To migrate from HoldSpeak, close the old process, place Mousekey.exe beside the existing `data` folder, and launch it. You can also rename the HoldSpeak folder to Mousekey. Future releases are available in the app.

- The panel opens on the first mapping. Scroll or drag to the last card to record a mouse button and then its shortcut. You can switch windows and return to a recording, or cancel it with the back arrow. The illustration highlights standard and side buttons. Other inputs show their reported number or function.
- Click a keycap or a mouse illustration to record that part again. To remove a mapping, open the three-dot menu, choose **编辑映射**, then click **删除** and **确认删除** on its card.
- Open **版本更新** in the three-dot menu to check GitHub Releases. If a new version is available, choose **更新并重启** to install it and reopen Mousekey. Your mappings are stored in `data/settings.json` beside the executable. Keep that folder with the app when moving it to another directory.

Mousekey uses the input monitoring and editable-field detection from the upstream project. [Upstream HoldSpeak](https://github.com/wantosure-cmd/HoldSpeak/tree/v0.1.25) · [Changelog](CHANGELOG.md) · [MIT License](LICENSE)
