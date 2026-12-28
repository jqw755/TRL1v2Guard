# TRL1v2Guard — 雷神屏幕挂灯 L1 v2 守护与无级调光助手

适用于 **雷神（ThundeRobot）屏幕挂灯 L1 v2**（WCH CH9326 HID 方案，`VID 0x1A86 / PID 0xE010`）的 Windows 轻量后台托盘工具，无需打开官方网页驱动即可完成无级调光与自动关灯守护。

## 核心功能

- **锁屏 / 息屏 / 睡眠自动关灯，解锁 / 亮屏自动重开**（默认开启，真实电源开关 `cmd=250`，重开自动恢复设定亮度与色温）
- **单次开启最长 N 小时自动关灯**（默认开启，默认 `11` 小时，支持 `0.1–24` 数值自定义）
- **每日定时自动关灯**（默认关闭，支持 `0–24` 点设置，`24:00` 按午夜 `00:00` 处理）
- **丝滑无级调光与一键场景**：支持点击直达、拖动、滚轮与方向键微调亮度（`0–100%`）与色温（`6000K–3000K`），内置 4 组常用场景预设
- **零轮询事件驱动**：基于 Win32 `WM_POWERBROADCAST`、`WM_DEVICECHANGE` 与 `SystemEvents`，支持 USB 热插拔感知、状态校准与开机自启

## 构建与测试

环境要求：Windows + [.NET 8 SDK](https://dotnet.microsoft.com/)

```powershell
# 运行核心协议与状态机自检测试
dotnet run --project TRL1v2Guard.Tests\TRL1v2Guard.Tests.csproj -c Release

# 打包单文件可执行程序到 dist\TRL1v2Guard.exe
dotnet publish TRL1v2Guard.csproj -c Release -r win-x64 -o dist
```

配置文件保存在 `%LocalAppData%\TRL1v2Guard\config.json`。
