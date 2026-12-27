# PadDesk

用 Xbox 蓝牙手柄操作 Windows 桌面。支持鼠标移动与拖拽、组合键、窗口切换、输入框聚焦和多套自定义方案。使用系统自带的 XInput 与 Win32 接口，无需额外驱动。

[下载 Windows x64 免安装版](https://github.com/YangCangShu/PadDesk/releases/latest)。解压后运行 `PadDesk.exe`，默认启动到系统托盘。双击托盘图标或再次运行程序打开主窗口。侧栏可切换简体中文和 English。

**English** — [Download the Windows x64 ZIP](https://github.com/YangCangShu/PadDesk/releases/latest), extract it and run `PadDesk.exe`. Double-click the tray icon or run the EXE again to open the dashboard. The main window follows Windows' display language and includes a language switch in the sidebar. Some dialogs and the guide are in Chinese.

## 默认操作

| 手柄 | 桌面动作 |
|---|---|
| 左摇杆、右摇杆 | 精细移动、快速移动。速度随推杆幅度变化 |
| LT、RT | 鼠标左键、右键，按住 LT 可拖选 |
| A、B、X、Y | 鼠标左键、Esc、F、空格 |
| 十字键 | 方向键 |
| View、Menu | Enter、F13 |
| L3、R3 | 聚焦可编辑输入框、Alt + Enter |
| 按住 LB 推左摇杆 | 选择窗口，松开确认，B 取消 |
| LB + 十字键 | 浏览器前台时，左右可长按连切标签页，上关闭、下恢复均为单次 |
| RB + 十字键 | 左右切换任务栏应用，上下切换同一应用的窗口，均可长按连切 |
| RB + 右摇杆 | 上下滚动 |

两根摇杆默认死区均为 1%，最高速度分别为 1,500 和 3,800 px/s。若光标漂移，可在“摇杆调节”中校准或增大死区。

默认开启 SayIt 兼容。当 SayIt 正在运行且映射开启时，实体右 Alt 单键会转发为 F13。请在 SayIt 中将说话快捷键设为 F13，或前往“增强功能”关闭转发。PadDesk 不会修改 SayIt 配置。

主窗口支持从手柄按键和快捷键库两个方向改键。配置默认保存在 `%LOCALAPPDATA%\PadDesk`。关闭窗口默认留在托盘，开机启动默认关闭。[完整使用说明](docs/使用说明.html) 可下载后离线打开。

## 采样与后台运行

启用映射时，活动采样周期为 4 毫秒，静置后为 12 毫秒。持续按键、拖动和滚动按时间处理，回中后的重复空闲帧跳过绑定计算。长时间不用时可关闭映射并收进托盘，此时约每秒检查一次连接。

控制台和按键映射页忽略死区内的抖动，摇杆调节页保留原始位置。界面根据状态变化更新，隐藏后停止动作预览。锁屏或系统休眠时释放按键并停止采样，恢复后重新检查回中状态。

## 开发与打包

在 Windows x64 上安装 .NET 10 SDK，进入仓库根目录。开发时可直接运行应用。

```powershell
dotnet run --project src/PadDesk
```

使用 PowerShell 7 执行完整构建、回归检查和打包。

```powershell
.\packaging\Build.ps1
```

首次发布需从 NuGet 获取微软运行时。输出位于 `artifacts/`，包含自带运行时的单文件 EXE、中文说明、许可文件、源码包和 SHA-256 清单。

## 代码结构

- `src/PadDesk.Core` 负责按键状态、摇杆曲线、冲突处理和配置存储。
- `src/PadDesk` 包含 WPF 界面、托盘、输入线程和 Windows 辅助功能。
- `tests/` 包含核心和 Windows 适配检查，使用模拟输出，不会控制真实桌面。

手柄电量按设备返回的档位显示。输入框聚焦仅使用公开的辅助功能控件，无法明确识别时会提示。任务栏切换主要适配 Windows 11 的中英文主任务栏。
