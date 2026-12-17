# WQ表情桥 (WQStickerBridge)

一个安全、原生、零封号风险的 Windows 桌面悬浮工具，专为解决 **PC 微信（3.x / 4.0）表情包无法直接拖入 QQ (QQNT / TIM)** 而设计，完整保留 **GIF 动图** 动画并支持智能修复无缝循环。

## 快速开始

- **直接下载使用**：前往 [GitHub Releases](https://github.com/Kagari22/WQStickerBridge/releases/latest) 下载最新的 `WQStickerBridge.exe`（或直接运行本仓库中的 `dist\WQStickerBridge.exe`）。
- **运行环境**：Windows 10 / 11 + [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)。

> 本工具仅使用 Windows 原生拖放（OLE `CF_HDROP`）、系统级录屏捕获（`WDA_EXCLUDEFROMCAPTURE`）、剪贴板监听与只读本地文件解析，**不注入微信 / QQ 进程，不读取内存，无封号风险**。

## 核心功能

### 1. 🎯 `Alt + S` 精准抓表情（完美兼容微信 4.0）
- 微信 4.0 禁止直接拖拽或右键复制表情包，使用顶部 **「🎯 抓表情 (Alt+S)」** 或随时按全局快捷键 **`Alt + S`**：
  - 悬停自动识别表情四边边界（自动避开微信头像和昵称），也支持手动自由框选；
  - 一键 **抓静图 (PNG)** 或 **录动图 (GIF)**（单次最长 **15 秒 / 约 250 帧**）；
  - 全程启用 Windows 原生 `WDA_EXCLUDEFROMCAPTURE`，所有选框、浮动条在录屏时系统底层自动剔除，画面纯净无边框残留。

### 2. ✨ 智能动图无缝循环修复 + 多候选循环对比编辑器
- **8×8 空间块活动度加权算法（v4）**：
  - 自动过滤随机飘雪、压缩抖动等背景噪点，精准锁定真正发生连贯动作的区域（如吐白气、眨眼、挥手）；
  - 支持稀疏局部动作、多动作串联周期、全屏滚动、3~5 帧超短循环、透明通道及轻微丢帧弹性容错；
  - 停止录制后自动算出最可能的多个高质量候选循环（如 **★ 推荐 · 周期无缝**、**从第1帧起**、**动作前置**、**备选相位**、**完整动作**），自动过滤 2 倍双循环冗余。
- **可视化循环裁剪器**：
  - 顶部候选卡片一键切换对比预览；
  - 帧时间轴支持 **横向滚动条、专属滚动滑块、`◀ / ▶` 翻页及鼠标滚轮横向浏览**，左键点击设起点、右键设终点；
  - 支持「👁 试看首尾衔接」、起止帧 `- / +` 逐帧微调以及 `0.75x ~ 1.5x` 播放倍速调节。

### 3. 🧲 实时吸附跟随微信 / QQ（互斥切换 + 最小化/打开同步）
- 标题栏提供 **「吸附微信」** 与 **「吸附QQ」** 两个互斥开关（同一时间仅跟随一个应用）：
  - 开启后通过 Windows `SetWinEventHook` + `DWMWA_EXTENDED_FRAME_BOUNDS` 实时跟随目标窗口拖动与缩放；
  - **同步最小化与恢复**：吸附期间，目标应用最小化或收进托盘时表情桥自动同步最小化；重新打开/恢复目标应用时表情桥自动同步恢复并贴靠在旁（且不抢占聊天输入框焦点）；
  - 多显示器工作区自适应（右侧空间不足时自动贴到左侧），手动拖开面板超过 25px 自动解除吸附。

### 4. 🧹 自动智能视觉去重
- **新表情入库自动查重提示**：无论是 `Alt + S` 抓取静图/录动图、剪贴板捕获、拖入还是导入文件，系统都会通过 **2D-DCT `pHash` + `dHash` + 平移容错 `12×12` 色彩布局 + 动图跨相位比对** 自动计算视觉相似度（即使手动框选偏移几个像素或格式不同也能准确识别）。
- 相似度达到阈值（默认 `86%`，可在设置中自由调整 `78% ~ 96%`）时自动弹出**双图对比去重窗口**（动图自动同步播放），支持一键：**去重保留已有 / 用新图替换已有 / 保留两张**。
- 设置页同时提供 **「🧹 立即扫描并清理库内相似表情」**，可随时排查并整理已有的相似表情。

### 5. 🖱️ 丝滑拖拽发送与日常管理
- **直接拖入 QQ 聊天框**：按住面板中任意表情直接拖入 QQ / TIM 聊天输入框松手即发，自动将静态/动态 **WebP** 转为 QQ 原生兼容的 **PNG / 动态 GIF**。
- **双击看原图**：双击面板里的表情可直接调用 Windows 默认图片查看器查看原图 / 动图；右键支持复制到 QQ 剪贴板、收藏置顶、重命名/标签搜索、定位文件与删除。
- **更多贴心细节**：全局快捷键 **`Alt + Q`** 呼出/隐藏、**▤ 迷你侧边栏模式**、系统托盘常驻、微信 3.x `CustomEmotion` / `.dat` 目录自动监控同步。

## 快捷键一览

| 快捷键 / 操作 | 功能 |
| :--- | :--- |
| `Alt + S` | 启动框选 / 点选抓取微信表情（静图 / 录 GIF） |
| `Alt + Q` | 全局显示 / 隐藏悬浮表情面板 |
| 左键按住表情拖动 | 直接拖入 QQ / TIM 等聊天输入框发送 |
| 双击表情 | 调用系统默认图片查看器打开查看 |
| 右键表情 | 复制到剪贴板、收藏、编辑标签、定位文件、删除 |

## 本地数据存储位置

- 表情库与配置保存在：`%LocalAppData%\WQStickerBridge\`（包含 `stickers\`、`thumbs\`、`library.json`、`settings.json`）。

## 从源码构建与测试

需要 `.NET 8.0 SDK (Windows)`：

```powershell
# 编译 Release
dotnet build src\WQStickerBridge\WQStickerBridge.csproj -c Release

# 运行全部 26 项自动化验证测试（含格式解码、自动裁切、多场景循环检测回归）
dotnet run --project tests\WQStickerBridge.Tests\WQStickerBridge.Tests.csproj -c Release

# 打包独立单文件 exe 到 dist\
dotnet publish src\WQStickerBridge\WQStickerBridge.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o dist
```
