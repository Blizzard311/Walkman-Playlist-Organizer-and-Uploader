# Walkman歌单整理上传工具（M3U8）

一个面向 Sony Walkman 的 Windows 桌面工具（已在A306上完成验证），支持通过 USB 上传歌曲、管理歌单，也可以在电脑上先整理好歌单。

由 Blizzard311 开发和维护。部分代码由 DeepSeek 和 Codex 辅助生成，各版本的验证范围见发布说明。本项目为非官方工具，与 Sony 无隶属关系。

## 下载与运行

从 [GitHub Releases](https://github.com/Blizzard311/Walkman-Playlist-Organizer-and-Uploader/releases/latest) 下载最新版 EXE，在 Windows 上双击运行。

## 主要功能

- **与 Walkman 自带 Music app 一致的排序** — 点击「按规则排序」，曲目会按相对路径逐级排列，顺序与设备自带 Music app 的文件夹排序一致。也可以拖拽曲目，手动调整顺序。
- **管理歌单** — 支持打开、新建、重命名和导出 `.m3u8`、`.m3u` 歌单。
- **上传歌曲** — 将电脑上的歌曲传到 Walkman 的指定文件夹，可一并上传同名歌词和封面。
- **从设备文件夹同步** — 扫描所选文件夹及其子文件夹，将找到的曲目同步到当前歌单，确认后手动保存。
- **检查曲目** — 查看歌单中的曲目文件是否还在对应目录。

## 连接 Walkman

用 USB 连接 Walkman，将设备切换到「文件传输」模式，然后在工具中点击「连接 Walkman」。如果想先在电脑上整理，点击「打开本地文件夹」。

整理完成后，将歌单保存到 Walkman 或电脑。上传歌曲后，记得保存歌单，才能写入新增的曲目记录。

## 从源码构建

在 Windows 上打开项目目录，使用 Windows PowerShell 和 .NET Framework C# 编译器构建：

```powershell
powershell -NoProfile -File .\build.ps1
```

构建发布版时传入标签，例如 `powershell -NoProfile -File .\build.ps1 -ReleaseTag v2.32.0`。脚本会核对 EXE 的产品版本和 Windows 文件版本。

USB/MTP 测试需要在 Windows 上连接实体 Walkman。仓库只包含工具源码和构建文件。
