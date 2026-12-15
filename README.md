# WQ表情桥 (WQStickerBridge)

一个安全、原生、零封号风险的 Windows 桌面悬浮工具，用于在 **微信** 和 **QQ (QQNT / TIM)** 之间流畅同步与拖拽表情包，完整保留 **GIF 动图** 动画。

## 快速开始

直接双击运行已编译好的单文件可执行程序：

- `dist\WQStickerBridge.exe`

> 本工具仅使用 Windows 原生拖放（OLE `CF_HDROP`）、剪贴板监听与只读本地文件解析，不注入微信/QQ 进程，不读取内存，无封号风险。

## 核心功能

1. **🎯 精准点选 / 框选抓表情（`Alt + S`，支持微信 4.0）**
   - 点击顶部 **「🎯 抓表情 (Alt+S)」** 或按全局快捷键 **`Alt + S`**，悬停自动高亮微信表情边界（也可手动框选），一键 **抓静图 (PNG)** 或 **录动图 (GIF)**。
   - 录屏过程启用 Windows 原生 `WDA_EXCLUDEFROMCAPTURE`，所有选框和录制浮动条均不会被录进画面。
2. **✨ 动图自动修复无缝循环 + 可视化循环裁剪器**
   - 录制动图时支持从头录满 1.5~2 个周期（最长 15 秒 / 约 250 帧），停止后自动通过多帧自相关算法识别**最佳单周期无缝循环**。
   - 弹出可视化循环预览器：实时预览循环效果、带时间轴滚动滑块与滚轮浏览、点击缩略图或微调起止帧滑块、支持 **试看首尾衔接** 与 **播放倍速调节**，确认后直接保存入库并复制到 QQ 剪贴板。
3. **🧲 实时吸附跟随微信 / QQ（互斥切换）**
   - 顶部支持 **「吸附微信」** 与 **「吸附QQ」**（严格互斥），开启后通过 Windows `SetWinEventHook` 实时跟随拖动与缩放自动停靠在旁（多显示器适配，手动拖开面板自动解除吸附）。
4. **面板内直接拖拽到 QQ 聊天框（保留 GIF 动图）**
   - 入库后的所有表情，按住左键拖入 QQ 聊天输入框即可随时发送，双击调用系统默认图片查看器查看原图/动图，自动将静态/动态 **WebP** 转为 QQ 原生兼容的 **PNG / 动态 GIF**。
   - 同时支持微信 3.x `CustomEmotion` 及自定义文件夹同步、**▤ 迷你侧边栏模式**、全局快捷键 **`Alt + Q`** 呼出/隐藏、系统托盘常驻、收藏与标签搜索。

## 本地数据存储位置

- 表情库与配置保存在：`%LocalAppData%\WQStickerBridge\`（包含 `stickers\`、`thumbs\`、`library.json`、`settings.json`）。

## 从源码构建

需要 `.NET 8.0 SDK (Windows)`：

```powershell
# 编译
dotnet build src\WQStickerBridge\WQStickerBridge.csproj -c Release

# 运行自动化验证测试
dotnet run --project tests\WQStickerBridge.Tests\WQStickerBridge.Tests.csproj -c Release

# 打包单文件 exe 到 dist\
dotnet publish src\WQStickerBridge\WQStickerBridge.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o dist
```
