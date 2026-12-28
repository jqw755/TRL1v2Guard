namespace TRL1v2Guard;

internal static class Program
{
    private const string MutexName = "Local\\TRL1v2Guard_SingleInstance_Mutex";
    internal const string ShowEventName = "Local\\TRL1v2Guard_ShowSettings_Event";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, MutexName, out bool isFirstInstance);
        if (!isFirstInstance)
        {
            // 已在后台运行时，通知已有实例弹出设置面板
            try
            {
                using var showEvent = EventWaitHandle.OpenExisting(ShowEventName);
                showEvent.Set();
            }
            catch
            {
                // 忽略唤醒异常
            }
            return;
        }

        ApplicationConfiguration.Initialize();

        bool startOpen = args.Any(a => a.Equals("--show", StringComparison.OrdinalIgnoreCase));
        using var context = new TrayApplicationContext(startOpen);
        Application.Run(context);
    }
}

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly SynchronizationContext _uiContext;
    private readonly AutomationService _service;
    private readonly NotifyIcon _notifyIcon;
    private readonly SettingsForm _settingsForm;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _registeredWait;

    private ToolStripMenuItem _miStatus = null!;
    private ToolStripMenuItem _miTogglePower = null!;
    private ToolStripMenuItem _miLockAutoOff = null!;
    private ToolStripMenuItem _miMaxHours = null!;
    private ToolStripMenuItem _miDailyOff = null!;
    private ToolStripMenuItem _miCalibrateOn = null!;
    private ToolStripMenuItem _miCalibrateOff = null!;
    private ToolStripMenuItem _miAutoStart = null!;

    private Icon? _currentIcon;
    private bool _lastIconConnected;
    private bool _lastIconLampOn;
    private bool _hasIcon;
    private string _lastTooltip = string.Empty;

    public TrayApplicationContext(bool showOnStart)
    {
        // 确保在无可见窗体时也能拿到有效的 WinForms 主线程同步上下文
        _uiContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(_uiContext);

        var config = ConfigStore.Load();
        _service = new AutomationService(config, _uiContext);
        _settingsForm = new SettingsForm(_service);

        var menu = BuildContextMenu();
        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = menu,
            Visible = true
        };
        // 左键单击托盘图标直接弹出/收起无级调光与设置面板
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (_settingsForm.Visible && _settingsForm.WindowState != FormWindowState.Minimized)
            {
                _settingsForm.Hide();
            }
            else
            {
                ShowSettingsWindow();
            }
        };

        _service.StateChanged += OnStateChanged;
        _service.RuntimeTick += OnRuntimeTick;
        _service.NotificationRequested += OnNotificationRequested;

        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        _registeredWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) =>
        {
            _uiContext.Post(_ => ShowSettingsWindow(), null);
        }, null, -1, false);

        RefreshTrayUi(includeRegistry: true);

        if (showOnStart)
        {
            ShowSettingsWindow();
        }
        else
        {
            _notifyIcon.ShowBalloonTip(
                2500,
                "雷神 L1 v2 挂灯控制中心已启动",
                "左键单击托盘图标随时无级调光，右键可快速开关灯与配置规则。",
                ToolTipIcon.Info);
        }
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip();

        _miStatus = new ToolStripMenuItem("检测中...") { Enabled = false };
        _miTogglePower = new ToolStripMenuItem("立即关灯", null, (_, _) => _service.ManualToggleAsync());

        _miLockAutoOff = new ToolStripMenuItem("锁屏 / 息屏自动关灯（解锁重开）", null, (_, _) =>
        {
            _service.UpdateConfig(c => c.LockScreenAutoOffEnabled = !c.LockScreenAutoOffEnabled);
        });

        _miMaxHours = new ToolStripMenuItem("单次最长 11 小时自动关灯", null, (_, _) =>
        {
            _service.UpdateConfig(c => c.MaxOnHoursEnabled = !c.MaxOnHoursEnabled);
        });

        _miDailyOff = new ToolStripMenuItem("每日定时自动关灯", null, (_, _) =>
        {
            _service.UpdateConfig(c => c.DailyOffEnabled = !c.DailyOffEnabled, resetDailySchedule: true);
        });

        var miCalibrateRoot = new ToolStripMenuItem("状态校准（不发指令）");
        _miCalibrateOn = new ToolStripMenuItem("标记当前灯为「开灯」", null, (_, _) => _service.CalibrateLampState(true));
        _miCalibrateOff = new ToolStripMenuItem("标记当前灯为「关灯」", null, (_, _) => _service.CalibrateLampState(false));
        miCalibrateRoot.DropDownItems.Add(_miCalibrateOn);
        miCalibrateRoot.DropDownItems.Add(_miCalibrateOff);

        var miOpenSettings = new ToolStripMenuItem("打开设置与调光面板...", null, (_, _) => ShowSettingsWindow());
        _miAutoStart = new ToolStripMenuItem("开机自动启动", null, (_, _) =>
        {
            bool target = !ConfigStore.IsAutoStartEnabled();
            ConfigStore.SetAutoStart(target);
            RefreshTrayUi(includeRegistry: true);
        });
        var miExit = new ToolStripMenuItem("退出", null, (_, _) => ExitApplication());

        menu.Items.AddRange(new ToolStripItem[]
        {
            _miStatus,
            _miTogglePower,
            new ToolStripSeparator(),
            _miLockAutoOff,
            _miMaxHours,
            _miDailyOff,
            new ToolStripSeparator(),
            miCalibrateRoot,
            miOpenSettings,
            _miAutoStart,
            new ToolStripSeparator(),
            miExit
        });

        menu.Opening += (_, _) => RefreshTrayUi(includeRegistry: true);
        return menu;
    }

    private void OnStateChanged()
    {
        _uiContext.Post(_ =>
        {
            if (!_settingsForm.IsDisposed) RefreshTrayUi(includeRegistry: false);
        }, null);
    }

    private void OnRuntimeTick()
    {
        // 仅在托盘悬停文本（分钟级）实际变化时才更新，避免每秒重刷菜单和读注册表
        UpdateTrayTooltipIfChanged();
    }

    private void OnNotificationRequested(string title, string message)
    {
        _uiContext.Post(_ =>
        {
            if (!_settingsForm.IsDisposed)
            {
                _notifyIcon.ShowBalloonTip(3500, title, message, ToolTipIcon.Info);
            }
        }, null);
    }

    private string BuildTooltipText()
    {
        string statusShort = !_service.DeviceConnected
            ? "未连接"
            : (_service.LampOn ? "开灯" : "关灯");

        string tooltip;
        if (_service.LampOn)
        {
            var dur = _service.GetCurrentOnDuration() ?? TimeSpan.Zero;
            tooltip = $"雷神 L1 v2 · 开灯 (已亮 {(int)dur.TotalHours}h{dur.Minutes:D2}m)";
        }
        else
        {
            tooltip = $"雷神 L1 v2 · {statusShort}";
        }
        // Windows NotifyIcon.Text 限制最大 63 字符
        return tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    private void UpdateTrayTooltipIfChanged()
    {
        string tooltip = BuildTooltipText();
        if (tooltip == _lastTooltip) return;
        _lastTooltip = tooltip;
        _notifyIcon.Text = tooltip;
        _miStatus.Text = tooltip;
    }

    private void RefreshTrayUi(bool includeRegistry)
    {
        var cfg = _service.Config;

        if (!_hasIcon || _lastIconConnected != _service.DeviceConnected || _lastIconLampOn != _service.LampOn)
        {
            var nextIcon = TrayIconFactory.CreateStatusIcon(_service.DeviceConnected, _service.LampOn);
            _notifyIcon.Icon = nextIcon;
            _currentIcon?.Dispose();
            _currentIcon = nextIcon;
            _lastIconConnected = _service.DeviceConnected;
            _lastIconLampOn = _service.LampOn;
            _hasIcon = true;
        }

        UpdateTrayTooltipIfChanged();

        _miTogglePower.Enabled = !_service.PowerOpInFlight;
        _miTogglePower.Text = _service.PowerOpInFlight
            ? "切换中..."
            : (_service.LampOn ? "立即关灯" : "立即开灯");
        _miLockAutoOff.Checked = cfg.LockScreenAutoOffEnabled;
        _miMaxHours.Text = $"单次最长 {AutomationService.FormatHours(cfg.MaxOnHours)} 小时自动关灯";
        _miMaxHours.Checked = cfg.MaxOnHoursEnabled;
        _miDailyOff.Text = $"每日定时关灯（{cfg.DailyOffHour:D2}:{cfg.DailyOffMinute:D2}）";
        _miDailyOff.Checked = cfg.DailyOffEnabled;
        _miCalibrateOn.Checked = _service.LampOn;
        _miCalibrateOff.Checked = !_service.LampOn;
        if (includeRegistry)
        {
            _miAutoStart.Checked = ConfigStore.IsAutoStartEnabled();
        }
    }

    private void ShowSettingsWindow()
    {
        if (_settingsForm.IsDisposed) return;
        _settingsForm.RefreshFromService(includeRegistry: true);
        if (!_settingsForm.Visible)
        {
            _settingsForm.Show();
        }
        if (_settingsForm.WindowState == FormWindowState.Minimized)
        {
            _settingsForm.WindowState = FormWindowState.Normal;
        }
        _settingsForm.TopMost = true;
        _settingsForm.TopMost = false;
        _settingsForm.Activate();
    }

    private void ExitApplication()
    {
        _notifyIcon.Visible = false;
        _registeredWait.Unregister(null);
        _showEvent.Dispose();
        _service.StateChanged -= OnStateChanged;
        _service.RuntimeTick -= OnRuntimeTick;
        _service.NotificationRequested -= OnNotificationRequested;
        _service.Dispose();
        _settingsForm.Dispose();
        _currentIcon?.Dispose();
        _notifyIcon.Dispose();
        ExitThread();
    }
}
