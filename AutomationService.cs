using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace TRL1v2Guard;

/// <summary>
/// 后台自动化守护核心：事件驱动监听锁屏、息屏、睡眠、关机、USB 热插拔，以及单次超时与每日定时规则。
/// </summary>
public sealed class AutomationService : IDisposable
{
    private readonly AppConfig _config;
    private readonly HidLightController _controller;
    private readonly SynchronizationContext _uiContext;
    private readonly int _uiThreadId;
    private readonly SystemMonitorWindow _monitorWindow;
    private readonly System.Windows.Forms.Timer _tickTimer;
    private readonly List<string> _logs = new();
    private readonly object _logLock = new();

    private readonly object _dimmerLock = new();
    private int? _queuedBrightness;
    private int? _queuedColorTemp;
    private bool _dimmerPumpRunning;

    private bool _deviceConnected;
    private bool _lampOn;
    private DateTime? _lampTurnedOnAt;
    private bool _isLocked;
    private bool _isDisplayOff;
    private bool _isSuspended;
    private bool _autoOffPendingRestore;
    private bool _powerOpInFlight;
    private DateTime? _lastDailyOffDate;
    private CancellationTokenSource? _postTurnOnCts;
    private bool _disposed;

    /// <summary>仅在连接、开关、配置或日志发生实质变更时触发。</summary>
    public event Action? StateChanged;

    /// <summary>仅在亮灯期间每秒触发一次，用于轻量化刷新倒计时显示。</summary>
    public event Action? RuntimeTick;

    public event Action<string, string>? NotificationRequested;

    public AutomationService(AppConfig config, SynchronizationContext uiContext)
    {
        _config = config;
        _uiContext = uiContext;
        _uiThreadId = Environment.CurrentManagedThreadId;
        _controller = new HidLightController(config.LastUpdateFlag);
        _lampOn = config.LastKnownLampOn;
        _lampTurnedOnAt = _lampOn ? DateTime.Now : null;
        _deviceConnected = _controller.IsConnected();

        _monitorWindow = new SystemMonitorWindow(HidLightController.GetHidInterfaceGuid());
        _monitorWindow.DisplayPowerChanged += OnDisplayPowerChanged;
        _monitorWindow.HidDevicesChanged += OnHidDevicesChanged;

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionEnding += OnSessionEnding;

        _tickTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _tickTimer.Tick += OnTick;
        _tickTimer.Start();

        AddLog(_deviceConnected
            ? $"已连接雷神 L1 v2，当前状态：{(_lampOn ? "开灯" : "关灯")}"
            : "未检测到雷神 L1 v2，等待 USB 接入...");
    }

    public AppConfig Config => _config;
    public bool DeviceConnected => _deviceConnected;
    public bool LampOn => _lampOn;
    public bool AutoOffPendingRestore => _autoOffPendingRestore;
    public bool PowerOpInFlight => _powerOpInFlight;

    public IReadOnlyList<string> GetLogs()
    {
        lock (_logLock) return _logs.ToArray();
    }

    public TimeSpan? GetCurrentOnDuration()
    {
        if (!_lampOn || !_lampTurnedOnAt.HasValue) return null;
        var span = DateTime.Now - _lampTurnedOnAt.Value;
        return span < TimeSpan.Zero ? TimeSpan.Zero : span;
    }

    public TimeSpan? GetRemainingMaxOnDuration()
    {
        if (!_config.MaxOnHoursEnabled || !_lampOn || !_lampTurnedOnAt.HasValue) return null;
        var limit = TimeSpan.FromHours((double)_config.MaxOnHours);
        var remain = limit - (DateTime.Now - _lampTurnedOnAt.Value);
        return remain < TimeSpan.Zero ? TimeSpan.Zero : remain;
    }

    public void UpdateConfig(Action<AppConfig> mutator, bool resetDailySchedule = false)
    {
        mutator(_config);
        _config.Normalize();
        if (resetDailySchedule)
        {
            _lastDailyOffDate = null;
        }
        SaveConfigSnapshot();
        NotifyStateChanged();
    }

    /// <summary>
    /// 仅修正软件内部记录的开关状态，不向硬件发送指令（用于手动触控灯身后对齐）。
    /// </summary>
    public void CalibrateLampState(bool isCurrentlyOn)
    {
        CancelPendingPostTurnOn();
        _lampOn = isCurrentlyOn;
        _autoOffPendingRestore = false;
        _lampTurnedOnAt = isCurrentlyOn ? DateTime.Now : null;
        SaveConfigSnapshot();
        AddLog($"已手动校准状态为：{(isCurrentlyOn ? "开灯" : "关灯")}（未发送指令）");
        NotifyStateChanged();
    }

    /// <summary>
    /// 异步执行手动开/关灯，避免 1.5s 固件冷却期阻塞 UI 主线程。
    /// </summary>
    public void ManualToggleAsync()
    {
        if (_powerOpInFlight || _disposed) return;

        bool targetTurnOff = _lampOn;
        _powerOpInFlight = true;
        CancelPendingPostTurnOn();
        NotifyStateChanged();

        _ = Task.Run(() =>
        {
            bool ok = _controller.SendPowerToggle(out string? err);
            bool connected = ok || _controller.IsConnected();
            RunOnUiAsync(() =>
            {
                _powerOpInFlight = false;
                if (targetTurnOff)
                {
                    ApplyTurnOffResult(ok, connected, err, "手动关灯", markPendingRestore: false, showBalloon: false);
                }
                else
                {
                    ApplyTurnOnResult(ok, connected, err, "手动开灯", applyDefaults: true);
                }
            });
        });
    }

    /// <summary>
    /// 丝滑无级调节亮度（后台合并最新值异步发送，不阻塞拖动帧率）。
    /// </summary>
    public void QueueBrightness(int percent, bool persist = false)
    {
        CancelPendingPostTurnOn();
        percent = Math.Clamp(percent, 0, 100);
        _config.DefaultBrightness = percent;
        lock (_dimmerLock)
        {
            _queuedBrightness = percent;
            StartDimmerPumpLocked();
        }
        if (persist) SaveConfigSnapshot();
    }

    /// <summary>
    /// 丝滑无级调节色温（后台合并最新值异步发送，不阻塞拖动帧率）。
    /// </summary>
    public void QueueColorTemp(int percent, bool persist = false)
    {
        CancelPendingPostTurnOn();
        percent = Math.Clamp(percent, 0, 100);
        _config.DefaultColorTemp = percent;
        lock (_dimmerLock)
        {
            _queuedColorTemp = percent;
            StartDimmerPumpLocked();
        }
        if (persist) SaveConfigSnapshot();
    }

    /// <summary>
    /// 一键应用预设场景（同时设置亮度与色温并持久化）。
    /// </summary>
    public void ApplyPreset(string name, int brightness, int colorTemp)
    {
        CancelPendingPostTurnOn();
        brightness = Math.Clamp(brightness, 0, 100);
        colorTemp = Math.Clamp(colorTemp, 0, 100);
        _config.DefaultBrightness = brightness;
        _config.DefaultColorTemp = colorTemp;
        lock (_dimmerLock)
        {
            _queuedColorTemp = colorTemp;
            _queuedBrightness = brightness;
            StartDimmerPumpLocked();
        }
        SaveConfigSnapshot();
        AddLog($"已切换场景「{name}」（亮度 {brightness}%，色温 {colorTemp}%）");
        NotifyStateChanged();
    }

    public void CommitLightingConfig() => SaveConfigSnapshot();

    private void StartDimmerPumpLocked()
    {
        if (_dimmerPumpRunning) return;
        _dimmerPumpRunning = true;

        _ = Task.Run(() =>
        {
            bool sentAnySuccess = false;
            try
            {
                while (!_disposed)
                {
                    int? nextBright;
                    int? nextColor;
                    lock (_dimmerLock)
                    {
                        nextBright = _queuedBrightness;
                        nextColor = _queuedColorTemp;
                        _queuedBrightness = null;
                        _queuedColorTemp = null;

                        if (!nextBright.HasValue && !nextColor.HasValue)
                        {
                            _dimmerPumpRunning = false;
                            break;
                        }
                    }

                    bool roundOk = false;
                    string? lastErr = null;

                    if (nextColor.HasValue)
                    {
                        if (_controller.SetColorTemp(nextColor.Value, out string? err)) roundOk = true;
                        else lastErr = err;
                    }

                    if (nextBright.HasValue)
                    {
                        if (_controller.SetBrightness(nextBright.Value, out string? err)) roundOk = true;
                        else lastErr = err;
                    }

                    if (roundOk)
                    {
                        sentAnySuccess = true;
                        _deviceConnected = true;
                    }
                    else if (lastErr != null)
                    {
                        bool nowConnected = _controller.IsConnected();
                        RunOnUiAsync(() =>
                        {
                            _deviceConnected = nowConnected;
                            AddLog($"无级调光失败：{lastErr}");
                            NotifyStateChanged();
                        });
                    }
                }
            }
            finally
            {
                lock (_dimmerLock) _dimmerPumpRunning = false;
                // 队列排空后统一持久化最新 LastUpdateFlag，消除重启后重复包风险
                if (sentAnySuccess && !_disposed)
                {
                    SaveConfigSnapshot();
                }
            }
        });
    }

    private void OnHidDevicesChanged()
    {
        _controller.InvalidateCachedPath();
        _ = Task.Run(() =>
        {
            if (_disposed) return;
            bool nowConnected = _controller.IsConnected();
            RunOnUiAsync(() =>
            {
                if (nowConnected == _deviceConnected) return;
                _deviceConnected = nowConnected;
                AddLog(nowConnected ? "检测到雷神 L1 v2 已接入" : "雷神 L1 v2 USB 已断开");
                NotifyStateChanged();
            });
        });
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        RunOnUiAsync(() =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                _isLocked = true;
                HandleScreenStateTransition("系统锁屏", synchronous: false);
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                _isLocked = false;
                HandleScreenStateTransition("系统解锁", synchronous: false);
            }
        });
    }

    private void OnDisplayPowerChanged(bool displayOn)
    {
        bool newOff = !displayOn;
        if (_isDisplayOff == newOff) return;
        _isDisplayOff = newOff;
        HandleScreenStateTransition(displayOn ? "显示器亮屏" : "显示器息屏", synchronous: false);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            // 同步切回 UI 线程，确保无竞态且在系统挂起前完成关灯指令发送
            RunOnUiSync(() =>
            {
                _isSuspended = true;
                HandleScreenStateTransition("系统睡眠/休眠", synchronous: true);
            });
        }
        else if (e.Mode == PowerModes.Resume)
        {
            _ = Task.Delay(1200).ContinueWith(_ =>
            {
                if (_disposed) return;
                RunOnUiAsync(() =>
                {
                    _isSuspended = false;
                    _controller.InvalidateCachedPath();
                    HandleScreenStateTransition("系统从睡眠恢复", synchronous: false);
                });
            });
        }
    }

    private void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        RunOnUiSync(() =>
        {
            if (_config.LockScreenAutoOffEnabled && _lampOn)
            {
                TurnOffSync("系统关机/注销自动关灯", markPendingRestore: false, showBalloon: false);
            }
        });
    }

    private void HandleScreenStateTransition(string triggerReason, bool synchronous)
    {
        var decision = GuardRules.EvaluateScreenTransition(
            lockAutoOffEnabled: _config.LockScreenAutoOffEnabled,
            isLocked: _isLocked,
            isDisplayOff: _isDisplayOff,
            isSuspended: _isSuspended,
            lampOn: _lampOn,
            autoOffPendingRestore: _autoOffPendingRestore);

        if (decision == ScreenAction.TurnOff)
        {
            if (synchronous)
            {
                TurnOffSync($"{triggerReason}自动关灯", markPendingRestore: true, showBalloon: false);
            }
            else
            {
                TurnOffAsync($"{triggerReason}自动关灯", markPendingRestore: true, showBalloon: false);
            }
        }
        else if (decision == ScreenAction.TurnOn)
        {
            TurnOnAsync($"{triggerReason}自动恢复开灯", applyDefaults: true);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.Now;

        // 1) 单次开启最长 N 小时自动关灯
        if (!_powerOpInFlight && GuardRules.IsMaxOnHoursReached(_config.MaxOnHoursEnabled, _lampOn, _lampTurnedOnAt, _config.MaxOnHours, now))
        {
            string label = FormatHours(_config.MaxOnHours);
            TurnOffAsync($"已连续开启满 {label} 小时，自动关灯", markPendingRestore: false, showBalloon: true);
        }

        // 2) 每日定时自动关灯（支持 0-24 点；24:00 等价 00:00）
        if (GuardRules.IsDailyOffTriggered(_config.DailyOffEnabled, _config.DailyOffHour, _config.DailyOffMinute, now, _lastDailyOffDate))
        {
            _lastDailyOffDate = now.Date;
            string timeLabel = $"{_config.DailyOffHour:D2}:{_config.DailyOffMinute:D2}";
            if (_lampOn)
            {
                TurnOffAsync($"已到每日定时 {timeLabel}，自动关灯", markPendingRestore: false, showBalloon: true);
            }
            else if (_autoOffPendingRestore)
            {
                // 锁屏期间过了每日定时点，取消解锁自动重开，防止次日意外误开
                _autoOffPendingRestore = false;
                AddLog($"已到每日定时 {timeLabel}（灯已关闭，已取消锁屏自动恢复）");
                NotifyStateChanged();
            }
        }

        // 亮灯期间仅派发轻量倒计时心跳，不触发全量 UI 重刷
        if (_lampOn)
        {
            RuntimeTick?.Invoke();
        }
    }

    private void TurnOffSync(string reason, bool markPendingRestore, bool showBalloon)
    {
        CancelPendingPostTurnOn();
        bool ok = _controller.SendPowerToggle(out string? err);
        bool connected = ok || _controller.IsConnected();
        ApplyTurnOffResult(ok, connected, err, reason, markPendingRestore, showBalloon);
    }

    private void TurnOffAsync(string reason, bool markPendingRestore, bool showBalloon)
    {
        if (_powerOpInFlight || _disposed) return;
        _powerOpInFlight = true;
        CancelPendingPostTurnOn();
        NotifyStateChanged();

        _ = Task.Run(() =>
        {
            bool ok = _controller.SendPowerToggle(out string? err);
            bool connected = ok || _controller.IsConnected();
            RunOnUiAsync(() =>
            {
                _powerOpInFlight = false;
                ApplyTurnOffResult(ok, connected, err, reason, markPendingRestore, showBalloon);
            });
        });
    }

    private void TurnOnAsync(string reason, bool applyDefaults)
    {
        if (_powerOpInFlight || _disposed) return;
        _powerOpInFlight = true;
        CancelPendingPostTurnOn();
        NotifyStateChanged();

        _ = Task.Run(() =>
        {
            bool ok = _controller.SendPowerToggle(out string? err);
            bool connected = ok || _controller.IsConnected();
            RunOnUiAsync(() =>
            {
                _powerOpInFlight = false;
                ApplyTurnOnResult(ok, connected, err, reason, applyDefaults);
            });
        });
    }

    private void ApplyTurnOffResult(bool ok, bool connected, string? err, string reason, bool markPendingRestore, bool showBalloon)
    {
        _deviceConnected = connected;
        if (!ok)
        {
            AddLog($"{reason}失败：{err}");
            NotifyStateChanged();
            return;
        }

        _lampOn = false;
        _lampTurnedOnAt = null;
        _autoOffPendingRestore = markPendingRestore;
        SaveConfigSnapshot();
        AddLog(reason);
        NotifyStateChanged();

        if (showBalloon)
        {
            NotificationRequested?.Invoke("雷神 L1 v2 挂灯守护", reason);
        }
    }

    private void ApplyTurnOnResult(bool ok, bool connected, string? err, string reason, bool applyDefaults)
    {
        _deviceConnected = connected;
        if (!ok)
        {
            AddLog($"{reason}失败：{err}");
            NotifyStateChanged();
            return;
        }

        _lampOn = true;
        _lampTurnedOnAt = DateTime.Now;
        _autoOffPendingRestore = false;
        SaveConfigSnapshot();
        AddLog($"{reason}（目标亮度 {_config.DefaultBrightness}%，色温 {_config.DefaultColorTemp}%）");
        NotifyStateChanged();

        if (applyDefaults)
        {
            var cts = new CancellationTokenSource();
            _postTurnOnCts = cts;
            int targetColor = _config.DefaultColorTemp;
            int targetBright = _config.DefaultBrightness;

            // 开灯渐变完成后补发默认色温和亮度，避免被固件冷却期吞掉
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1500, cts.Token);
                    if (cts.Token.IsCancellationRequested) return;
                    _controller.SetColorTemp(targetColor, out _);

                    await Task.Delay(250, cts.Token);
                    if (cts.Token.IsCancellationRequested) return;
                    _controller.SetBrightness(targetBright, out _);

                    SaveConfigSnapshot();
                }
                catch (OperationCanceledException)
                {
                    // 期间被快速关灯或用户已手动调光，取消补发
                }
            });
        }
    }

    private void CancelPendingPostTurnOn()
    {
        if (_postTurnOnCts != null)
        {
            _postTurnOnCts.Cancel();
            _postTurnOnCts.Dispose();
            _postTurnOnCts = null;
        }
    }

    private void SaveConfigSnapshot()
    {
        _config.LastUpdateFlag = _controller.CurrentFlag;
        _config.LastKnownLampOn = _lampOn;
        ConfigStore.Save(_config);
    }

    private void RunOnUiAsync(Action action)
    {
        if (_disposed) return;
        _uiContext.Post(_ =>
        {
            if (!_disposed) action();
        }, null);
    }

    private void RunOnUiSync(Action action)
    {
        if (_disposed) return;
        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            action();
        }
        else
        {
            _uiContext.Send(_ =>
            {
                if (!_disposed) action();
            }, null);
        }
    }

    private void AddLog(string message)
    {
        string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
        lock (_logLock)
        {
            _logs.Insert(0, entry);
            if (_logs.Count > 30) _logs.RemoveAt(_logs.Count - 1);
        }
    }

    private void NotifyStateChanged() => StateChanged?.Invoke();

    public static string FormatHours(decimal hours)
    {
        return hours == Math.Truncate(hours)
            ? ((int)hours).ToString()
            : hours.ToString("0.#");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        CancelPendingPostTurnOn();
        _tickTimer.Stop();
        _tickTimer.Dispose();

        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionEnding -= OnSessionEnding;

        _monitorWindow.DisplayPowerChanged -= OnDisplayPowerChanged;
        _monitorWindow.HidDevicesChanged -= OnHidDevicesChanged;
        _monitorWindow.Dispose();
    }

    /// <summary>
    /// 隐藏消息窗口：事件驱动接收显示器息屏/亮屏 (WM_POWERBROADCAST) 与 HID 热插拔 (WM_DEVICECHANGE)。
    /// </summary>
    private sealed class SystemMonitorWindow : NativeWindow, IDisposable
    {
        private const int WM_POWERBROADCAST = 0x0218;
        private const int PBT_POWERSETTINGCHANGE = 0x8013;
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        private const int DBT_DEVTYP_DEVICEINTERFACE = 0x00000005;
        private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;

        // GUID_CONSOLE_DISPLAY_STATE: 0=Off, 1=On, 2=Dimmed
        private static readonly Guid GuidConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

        private IntPtr _powerNotifyHandle;
        private IntPtr _deviceNotifyHandle;
        private bool _firstDisplayNotificationSkipped;

        public event Action<bool>? DisplayPowerChanged;
        public event Action? HidDevicesChanged;

        public SystemMonitorWindow(Guid hidInterfaceGuid)
        {
            CreateHandle(new CreateParams { Caption = "TRL1v2Guard_SystemMonitor" });

            Guid displayGuid = GuidConsoleDisplayState;
            _powerNotifyHandle = RegisterPowerSettingNotification(Handle, ref displayGuid, DEVICE_NOTIFY_WINDOW_HANDLE);

            var filter = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_classguid = hidInterfaceGuid
            };
            _deviceNotifyHandle = RegisterDeviceNotification(Handle, ref filter, DEVICE_NOTIFY_WINDOW_HANDLE);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_POWERBROADCAST && (int)m.WParam == PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                var setting = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(m.LParam);
                if (setting.PowerSetting == GuidConsoleDisplayState && setting.DataLength >= 4)
                {
                    int state = setting.Data;
                    if (!_firstDisplayNotificationSkipped)
                    {
                        _firstDisplayNotificationSkipped = true;
                    }
                    else if (state == 0)
                    {
                        DisplayPowerChanged?.Invoke(false);
                    }
                    else if (state == 1)
                    {
                        DisplayPowerChanged?.Invoke(true);
                    }
                }
            }
            else if (m.Msg == WM_DEVICECHANGE)
            {
                int evt = (int)m.WParam;
                if (evt == DBT_DEVICEARRIVAL || evt == DBT_DEVICEREMOVECOMPLETE)
                {
                    HidDevicesChanged?.Invoke();
                }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (_powerNotifyHandle != IntPtr.Zero)
            {
                UnregisterPowerSettingNotification(_powerNotifyHandle);
                _powerNotifyHandle = IntPtr.Zero;
            }
            if (_deviceNotifyHandle != IntPtr.Zero)
            {
                UnregisterDeviceNotification(_deviceNotifyHandle);
                _deviceNotifyHandle = IntPtr.Zero;
            }
            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        private struct POWERBROADCAST_SETTING
        {
            public Guid PowerSetting;
            public uint DataLength;
            public int Data;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            public short dbcc_name;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid powerSettingGuid, int flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, ref DEV_BROADCAST_DEVICEINTERFACE notificationFilter, int flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterDeviceNotification(IntPtr handle);
    }
}

public enum ScreenAction
{
    None,
    TurnOff,
    TurnOn
}

/// <summary>
/// 纯函数守护规则判定，便于离线单元测试验证关键状态流转与时间边界。
/// </summary>
public static class GuardRules
{
    public static ScreenAction EvaluateScreenTransition(
        bool lockAutoOffEnabled,
        bool isLocked,
        bool isDisplayOff,
        bool isSuspended,
        bool lampOn,
        bool autoOffPendingRestore)
    {
        if (!lockAutoOffEnabled) return ScreenAction.None;

        bool screenActive = !isLocked && !isDisplayOff && !isSuspended;
        if (!screenActive)
        {
            return lampOn ? ScreenAction.TurnOff : ScreenAction.None;
        }

        return (!lampOn && autoOffPendingRestore) ? ScreenAction.TurnOn : ScreenAction.None;
    }

    public static bool IsMaxOnHoursReached(bool enabled, bool lampOn, DateTime? turnedOnAt, decimal maxOnHours, DateTime now)
    {
        if (!enabled || !lampOn || !turnedOnAt.HasValue) return false;
        return (now - turnedOnAt.Value).TotalHours >= (double)maxOnHours;
    }

    public static bool IsDailyOffTriggered(bool enabled, int dailyHour, int dailyMinute, DateTime now, DateTime? lastTriggeredDate)
    {
        if (!enabled) return false;
        int targetHour = dailyHour == 24 ? 0 : dailyHour;
        int targetMinute = dailyHour == 24 ? 0 : dailyMinute;
        return now.Hour == targetHour && now.Minute == targetMinute && lastTriggeredDate != now.Date;
    }

    public static int ColorTempPercentToKelvin(int percent) => 6000 - Math.Clamp(percent, 0, 100) * 30;
}
