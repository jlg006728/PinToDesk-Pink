# PinToDesk-Pink 🌸

> 少女粉定制版 Windows 桌面待办工具 —— 在原版 PinToDesk 的流畅体验上，加入粉色主题、任务计时、智能排序、隔日归档与 Agent 通知中枢。

[![.NET](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D6?logo=windows)](https://www.microsoft.com/windows)
[![License](https://img.shields.io/badge/License-AGPL--3.0-green)](#-许可证)

> [!IMPORTANT]
> 本项目是基于 [li5bo5/PinToDesk](https://github.com/li5bo5/PinToDesk) 的**个人定制分支**。底层架构与原版交互来自原项目，在此向原作者 **li5bo5** 致以诚挚感谢。本分支改动集中于视觉主题与日程管理增强，并遵循原项目的 AGPL-3.0 协议。

---

## 🌟 定制版特色（相比原版新增）

### 1. 🌸 少女粉主题
默认启用 `Pink` 主题：淡粉→淡黄柔和渐变、玫粉色边框与文字、顶部玫红置顶指示线。图标统一为粉色系花朵（💖 重要 / 🌸 普通 / 🌼 次要 / 💗 已完成），勾选框换成玫粉底白勾。设置中心可随时切回原版主题。

### 2. ⏱️ 任务计时（正计时 / 倒计时）
每个待办可单独设置计时模式：
- **正计时**：累计用时，精确到秒，显示 `时:分:秒`（如 `00:01:05`）
- **倒计时**：自定义时 / 分 / 秒，到时自动停表并弹出托盘气泡提醒
- 列表项上 **左键点击开始/暂停，右键点击重置**，状态持久化，重启不丢失

### 3. 📊 智能排序
待办自动按规则归位，无需手动整理：
- **未完成项**：先按紧急程度（💖 重要 → 🌸 普通 → 🌼 次要），同级按截止时间升序（无截止时间的排在该级最后）
- **已完成项**：自动沉底、划线显示，并按完成时间从早到晚排列

### 4. 📖 隔日归档与历史回查
- 勾选完成的任务**当天划线保留**在列表
- **跨过次日凌晨 4:00** 后自动移出列表、写入归档（一天以凌晨 4 点为界）
- 标题栏 **📖 历史按钮** 按"4 点分界的自然日"分组回查每天完成了哪些任务

### 5. 🔔 Agent 任务通知栏
唤出日程面板时侧边显示 Agent 任务完成通知，读取 Windows 通知中心的完成消息，按时间升序排列（越早完成越靠前），**双击即删除**已处理通知。

> 💡 以上功能均保留原版全部能力：Fluent 磨砂质感、`Win+D` 免疫、`Ctrl+D` 全局快捷键、拖拽排序、回收站、多显示器 DPI 适配、鼠标穿透等。

---

## 📥 下载安装

前往 [Releases 页面](../../releases) 下载最新版 `PinToDesk-Pink-v*.zip`，解压后双击 `PinToDesk.exe` 即可运行。

> [!NOTE]
> 本版本为**框架依赖版**，需系统已安装 [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0/runtime)（Windows 10/11 通常已预装）。压缩包内 `e_sqlite3.dll` 为通知读取所需依赖，请与 exe 保持同一目录。

### 开机自启（可选）
托盘图标右键 → 「偏好设置」→ 勾选「开机时自动启动」；或手动添加注册表项：

```powershell
HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run
名称: PinToDesk
值:   "你的解压路径\PinToDesk.exe"
```

---

## 🖱️ 操作说明

| 操作 | 方法 |
|------|------|
| 唤出 / 隐藏日程面板 | 全局快捷键 `Ctrl + D`，或双击托盘图标 |
| 新建待办 | 双击列表空白处，或标题栏 `＋` 按钮 |
| 编辑待办 | 双击条目文字，或悬停点击右侧 `✎` |
| 设置计时 | 新建/编辑弹窗中选择计时模式与时长 |
| 开始 / 暂停计时 | 列表项上左键点击计时文本 |
| 重置计时 | 列表项上右键点击计时文本 |
| 完成任务 | 点击条目左侧勾选框（当天划线，隔日归档） |
| 查看完成历史 | 标题栏 `📖` 历史按钮 |
| 拖拽排序 | 按住条目上下拖动 |
| 置顶 / 鼠标穿透 | 标题栏 `📌` / `⊙` 按钮 |
| 偏好设置 | 右键托盘图标 → 「偏好设置」（快捷键、主题、透明度、自启等） |

---

## 🛠️ 从源码构建

```powershell
git clone https://github.com/jlg006728/PinToDesk-Pink.git
cd PinToDesk-Pink
dotnet publish PinToDesk.csproj -c Release -r win-x64 --self-contained false -o Publish
```

技术栈：C# / WPF / .NET 8

## 💾 数据存储（绿色便携）

所有数据集中在程序同级 `Data/` 目录，拷贝整个文件夹即可完整迁移：

| 文件名 | 用途 |
| :--- | :--- |
| `Data/settings.jsonl` | 偏好配置（主题、透明度、快捷键、窗口布局等） |
| `Data/todos.jsonl` | 当前待办 |
| `Data/todo_archive.jsonl` | 隔日归档的已完成任务 |
| `Data/recycle_bin.jsonl` | 待办历史（回收站） |
| `Data/crash.log` | 异常诊断日志（仅异常时生成） |

---

## 📄 许可证

本项目遵循 [AGPL-3.0](LICENSE) 协议开源。原始项目版权归 **li5bo5** 所有，本分支的定制改动同样开放源码，欢迎 Fork 与贡献。
