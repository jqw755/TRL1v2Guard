using System.Drawing.Drawing2D;

namespace TRL1v2Guard;

/// <summary>
/// 雷神 L1 v2 挂灯无级调光与自动化规则控制面板。
/// </summary>
public sealed class SettingsForm : Form
{
    private static readonly Color BgRoot = Color.FromArgb(16, 19, 26);
    private static readonly Color BgCard = Color.FromArgb(26, 31, 42);
    private static readonly Color BorderCard = Color.FromArgb(46, 54, 72);
    private static readonly Color AccentCyan = Color.FromArgb(0, 228, 236);
    private static readonly Color AccentGold = Color.FromArgb(255, 204, 88);
    private static readonly Color TextPrimary = Color.FromArgb(242, 245, 250);
    private static readonly Color TextSecondary = Color.FromArgb(154, 166, 186);

    private readonly AutomationService _service;
    private bool _updatingUi;

    private Label _lblConnBadge = null!;
    private Label _lblLampStatus = null!;
    private Label _lblRuntime = null!;
    private Button _btnTogglePower = null!;
    private Button _btnCalibrate = null!;

    private SmoothSlider _sldBrightness = null!;
    private Label _lblBrightnessVal = null!;
    private SmoothSlider _sldColorTemp = null!;
    private Label _lblColorTempVal = null!;

    private CheckBox _chkLockAutoOff = null!;
    private CheckBox _chkMaxHours = null!;
    private NumericUpDown _numMaxHours = null!;
    private CheckBox _chkDailyOff = null!;
    private NumericUpDown _numDailyHour = null!;
    private NumericUpDown _numDailyMinute = null!;
    private CheckBox _chkAutoStart = null!;
    private ListBox _lstLogs = null!;

    public SettingsForm(AutomationService service)
    {
        _service = service;

        InitializeWindow();
        BuildLayout();
        BindEvents();
        RefreshFromService();
    }

    private void InitializeWindow()
    {
        Text = "雷神 L1 v2 挂灯控制中心";
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(504, 676);
        BackColor = BgRoot;
        ForeColor = TextPrimary;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        DoubleBuffered = true;
        Icon = TrayIconFactory.CreateStatusIcon(true, true);
    }

    private void BuildLayout()
    {
        // 1. 顶部设备状态与主控卡片
        var cardStatus = CreateCard(16, 16, 472, 114);
        Controls.Add(cardStatus);

        cardStatus.Controls.Add(new Label
        {
            Text = "THUNDEROBOT L1 v2",
            Font = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold),
            ForeColor = AccentCyan,
            Location = new Point(16, 12),
            AutoSize = true
        });

        _lblConnBadge = new Label
        {
            Text = "检测中...",
            Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold),
            ForeColor = TextSecondary,
            Location = new Point(214, 15),
            AutoSize = true
        };
        cardStatus.Controls.Add(_lblConnBadge);

        _lblLampStatus = new Label
        {
            Text = "当前状态：开灯中",
            Font = new Font("Microsoft YaHei UI", 9.5f),
            ForeColor = TextPrimary,
            Location = new Point(16, 42),
            AutoSize = true
        };
        cardStatus.Controls.Add(_lblLampStatus);

        _lblRuntime = new Label
        {
            Text = "本次已亮：0 分钟",
            Font = new Font("Microsoft YaHei UI", 8.5f),
            ForeColor = TextSecondary,
            Location = new Point(16, 66),
            Size = new Size(288, 38)
        };
        cardStatus.Controls.Add(_lblRuntime);

        _btnTogglePower = new Button
        {
            Text = "立即关灯",
            Location = new Point(324, 18),
            Size = new Size(132, 42),
            FlatStyle = FlatStyle.Flat,
            BackColor = AccentCyan,
            ForeColor = Color.FromArgb(14, 18, 24),
            Font = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        _btnTogglePower.FlatAppearance.BorderSize = 0;
        cardStatus.Controls.Add(_btnTogglePower);

        _btnCalibrate = new Button
        {
            Text = "校准状态（不发指令）",
            Location = new Point(324, 68),
            Size = new Size(132, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(38, 45, 60),
            ForeColor = TextSecondary,
            Font = new Font("Microsoft YaHei UI", 8f),
            Cursor = Cursors.Hand
        };
        _btnCalibrate.FlatAppearance.BorderColor = BorderCard;
        cardStatus.Controls.Add(_btnCalibrate);

        // 2. 无级调光与一键场景卡片（替代官方网页）
        var cardLight = CreateCard(16, 142, 472, 188);
        Controls.Add(cardLight);

        cardLight.Controls.Add(new Label
        {
            Text = "无级调光 · 亮度与色温（支持点击直达 / 拖动 / 滚轮微调）",
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(16, 12),
            AutoSize = true
        });

        cardLight.Controls.Add(new Label
        {
            Text = "亮度",
            ForeColor = TextSecondary,
            Location = new Point(16, 44),
            AutoSize = true
        });

        _lblBrightnessVal = new Label
        {
            Text = "100%",
            ForeColor = AccentGold,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Location = new Point(360, 42),
            Size = new Size(96, 20),
            TextAlign = ContentAlignment.MiddleRight
        };
        cardLight.Controls.Add(_lblBrightnessVal);

        _sldBrightness = new SmoothSlider
        {
            Location = new Point(16, 64),
            Size = new Size(440, 26),
            Minimum = 0,
            Maximum = 100,
            Value = 100,
            Mode = SmoothSliderMode.Brightness
        };
        cardLight.Controls.Add(_sldBrightness);

        cardLight.Controls.Add(new Label
        {
            Text = "色温（冷白 6000K ↔ 暖光 3000K）",
            ForeColor = TextSecondary,
            Location = new Point(16, 96),
            AutoSize = true
        });

        _lblColorTempVal = new Label
        {
            Text = "40% · 4800K",
            ForeColor = AccentCyan,
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            Location = new Point(326, 94),
            Size = new Size(130, 20),
            TextAlign = ContentAlignment.MiddleRight
        };
        cardLight.Controls.Add(_lblColorTempVal);

        _sldColorTemp = new SmoothSlider
        {
            Location = new Point(16, 116),
            Size = new Size(440, 26),
            Minimum = 0,
            Maximum = 100,
            Value = 40,
            Mode = SmoothSliderMode.ColorTemp
        };
        cardLight.Controls.Add(_sldColorTemp);

        // 4 个快捷场景预设按钮（0%=6000K 冷白 -> 100%=3000K 暖光）
        AddPresetButton(cardLight, "默认工作", 16, 150, 104, () => ApplyPresetUi("默认工作", 100, 40));
        AddPresetButton(cardLight, "柔和护眼", 128, 150, 104, () => ApplyPresetUi("柔和护眼", 65, 70));
        AddPresetButton(cardLight, "夜间微光", 240, 150, 104, () => ApplyPresetUi("夜间微光", 25, 85));
        AddPresetButton(cardLight, "清冷提神", 352, 150, 104, () => ApplyPresetUi("清冷提神", 100, 15));

        // 3. 自动关灯规则卡片
        var cardRules = CreateCard(16, 342, 472, 178);
        Controls.Add(cardRules);

        cardRules.Controls.Add(new Label
        {
            Text = "自动关灯守护规则（真实电源开关）",
            Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Location = new Point(16, 12),
            AutoSize = true
        });

        _chkLockAutoOff = new CheckBox
        {
            Text = "锁屏 / 息屏自动关灯，解锁 / 亮屏自动重新开灯",
            ForeColor = TextPrimary,
            Location = new Point(18, 44),
            AutoSize = true,
            Cursor = Cursors.Hand
        };
        cardRules.Controls.Add(_chkLockAutoOff);

        _chkMaxHours = new CheckBox
        {
            Text = "单次开启最长",
            ForeColor = TextPrimary,
            Location = new Point(18, 82),
            AutoSize = true,
            Cursor = Cursors.Hand
        };
        cardRules.Controls.Add(_chkMaxHours);

        _numMaxHours = new NumericUpDown
        {
            Minimum = 0.1m,
            Maximum = 24m,
            DecimalPlaces = 1,
            Increment = 1m,
            Value = 11m,
            Location = new Point(134, 79),
            Size = new Size(68, 26),
            BackColor = Color.FromArgb(38, 45, 58),
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };
        cardRules.Controls.Add(_numMaxHours);

        cardRules.Controls.Add(new Label
        {
            Text = "小时自动关灯",
            ForeColor = TextPrimary,
            Location = new Point(210, 84),
            AutoSize = true
        });

        _chkDailyOff = new CheckBox
        {
            Text = "每日定时自动关灯",
            ForeColor = TextPrimary,
            Location = new Point(18, 120),
            AutoSize = true,
            Cursor = Cursors.Hand
        };
        cardRules.Controls.Add(_chkDailyOff);

        _numDailyHour = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 24,
            Value = 22,
            Location = new Point(162, 117),
            Size = new Size(54, 26),
            BackColor = Color.FromArgb(38, 45, 58),
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };
        cardRules.Controls.Add(_numDailyHour);

        cardRules.Controls.Add(new Label
        {
            Text = "点",
            ForeColor = TextSecondary,
            Location = new Point(220, 122),
            AutoSize = true
        });

        _numDailyMinute = new NumericUpDown
        {
            Minimum = 0,
            Maximum = 59,
            Value = 0,
            Location = new Point(242, 117),
            Size = new Size(54, 26),
            BackColor = Color.FromArgb(38, 45, 58),
            ForeColor = TextPrimary,
            BorderStyle = BorderStyle.FixedSingle
        };
        cardRules.Controls.Add(_numDailyMinute);

        cardRules.Controls.Add(new Label
        {
            Text = "分（0-24点）",
            ForeColor = TextSecondary,
            Location = new Point(300, 122),
            AutoSize = true
        });

        cardRules.Controls.Add(new Label
        {
            Text = "提示：固件为单键切换，请尽量通过本工具开关；若手动拍灯，点右上角校准即可。",
            Font = new Font("Microsoft YaHei UI", 8f),
            ForeColor = TextSecondary,
            Location = new Point(18, 152),
            AutoSize = true
        });

        // 4. 底部开机自启与日志卡片
        var cardLog = CreateCard(16, 532, 472, 128);
        Controls.Add(cardLog);

        _chkAutoStart = new CheckBox
        {
            Text = "随 Windows 开机自动启动（最小化至系统托盘）",
            ForeColor = TextPrimary,
            Location = new Point(16, 10),
            AutoSize = true,
            Cursor = Cursors.Hand
        };
        cardLog.Controls.Add(_chkAutoStart);

        _lstLogs = new ListBox
        {
            Location = new Point(16, 38),
            Size = new Size(440, 78),
            BackColor = Color.FromArgb(20, 24, 32),
            ForeColor = TextSecondary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 8.5f),
            SelectionMode = SelectionMode.None
        };
        cardLog.Controls.Add(_lstLogs);
    }

    private void AddPresetButton(Panel parent, string text, int x, int y, int width, Action onClick)
    {
        var btn = new Button
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(width, 28),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(36, 43, 58),
            ForeColor = TextPrimary,
            Font = new Font("Microsoft YaHei UI", 8.5f),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = Color.FromArgb(58, 68, 90);
        btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(48, 58, 78);
        btn.Click += (_, _) => onClick();
        parent.Controls.Add(btn);
    }

    private void ApplyPresetUi(string name, int brightness, int colorTemp)
    {
        _updatingUi = true;
        _sldBrightness.Value = brightness;
        _lblBrightnessVal.Text = $"{brightness}%";
        _sldColorTemp.Value = colorTemp;
        _lblColorTempVal.Text = FormatColorTemp(colorTemp);
        _updatingUi = false;

        _service.ApplyPreset(name, brightness, colorTemp);
    }

    private Panel CreateCard(int x, int y, int width, int height)
    {
        var panel = new Panel
        {
            Location = new Point(x, y),
            Size = new Size(width, height),
            BackColor = BgCard
        };
        panel.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderCard, 1f);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawRectangle(pen, 0, 0, panel.Width - 1, panel.Height - 1);
        };
        return panel;
    }

    private void BindEvents()
    {
        _btnTogglePower.Click += (_, _) => _service.ManualToggleAsync();
        _btnCalibrate.Click += (_, _) => _service.CalibrateLampState(!_service.LampOn);

        _sldBrightness.ValueChanged += (_, _) =>
        {
            if (_updatingUi) return;
            _lblBrightnessVal.Text = $"{_sldBrightness.Value}%";
            _service.QueueBrightness(_sldBrightness.Value, persist: !_sldBrightness.IsDragging);
        };
        _sldBrightness.DragFinished += (_, _) => _service.CommitLightingConfig();

        _sldColorTemp.ValueChanged += (_, _) =>
        {
            if (_updatingUi) return;
            _lblColorTempVal.Text = FormatColorTemp(_sldColorTemp.Value);
            _service.QueueColorTemp(_sldColorTemp.Value, persist: !_sldColorTemp.IsDragging);
        };
        _sldColorTemp.DragFinished += (_, _) => _service.CommitLightingConfig();

        _chkLockAutoOff.CheckedChanged += (_, _) =>
        {
            if (_updatingUi) return;
            _service.UpdateConfig(c => c.LockScreenAutoOffEnabled = _chkLockAutoOff.Checked);
        };

        _chkMaxHours.CheckedChanged += (_, _) =>
        {
            if (_updatingUi) return;
            _numMaxHours.Enabled = _chkMaxHours.Checked;
            _service.UpdateConfig(c => c.MaxOnHoursEnabled = _chkMaxHours.Checked);
        };

        _numMaxHours.ValueChanged += (_, _) =>
        {
            if (_updatingUi) return;
            _service.UpdateConfig(c => c.MaxOnHours = _numMaxHours.Value);
        };

        _chkDailyOff.CheckedChanged += (_, _) =>
        {
            if (_updatingUi) return;
            UpdateDailyInputsEnabled();
            _service.UpdateConfig(c => c.DailyOffEnabled = _chkDailyOff.Checked, resetDailySchedule: true);
        };

        _numDailyHour.ValueChanged += (_, _) =>
        {
            if (_updatingUi) return;
            if (_numDailyHour.Value == 24)
            {
                _updatingUi = true;
                _numDailyMinute.Value = 0;
                _updatingUi = false;
            }
            UpdateDailyInputsEnabled();
            _service.UpdateConfig(c =>
            {
                c.DailyOffHour = (int)_numDailyHour.Value;
                c.DailyOffMinute = (int)_numDailyMinute.Value;
            }, resetDailySchedule: true);
        };

        _numDailyMinute.ValueChanged += (_, _) =>
        {
            if (_updatingUi) return;
            _service.UpdateConfig(c => c.DailyOffMinute = (int)_numDailyMinute.Value, resetDailySchedule: true);
        };

        _chkAutoStart.CheckedChanged += (_, _) =>
        {
            if (_updatingUi) return;
            ConfigStore.SetAutoStart(_chkAutoStart.Checked);
        };

        _service.StateChanged += OnServiceStateChanged;
        _service.RuntimeTick += OnServiceRuntimeTick;

        // 仅在窗口显示时读取一次开机自启注册表，避免后台定时轮询读注册表
        VisibleChanged += (_, _) =>
        {
            if (Visible)
            {
                RefreshFromService(includeRegistry: true);
            }
        };

        // 点击关闭按钮仅隐藏到系统托盘，保持后台守护运行
        FormClosing += (_, e) =>
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    private static string FormatColorTemp(int percent)
    {
        int kelvin = GuardRules.ColorTempPercentToKelvin(percent);
        return $"{percent}% · {kelvin}K";
    }

    private void OnServiceStateChanged()
    {
        if (IsDisposed || !IsHandleCreated || !Visible) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(() => RefreshFromService(includeRegistry: false)));
        }
        else
        {
            RefreshFromService(includeRegistry: false);
        }
    }

    private void OnServiceRuntimeTick()
    {
        if (IsDisposed || !IsHandleCreated || !Visible) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(RefreshRuntimeLabel));
        }
        else
        {
            RefreshRuntimeLabel();
        }
    }

    private void RefreshRuntimeLabel()
    {
        if (_service.LampOn)
        {
            var onDur = _service.GetCurrentOnDuration() ?? TimeSpan.Zero;
            var rem = _service.GetRemainingMaxOnDuration();
            string onText = $"本次已亮：{(int)onDur.TotalHours} 小时 {onDur.Minutes} 分 {onDur.Seconds} 秒";
            string remText = rem.HasValue
                ? $"\n距超时自动关灯：{(int)rem.Value.TotalHours} 小时 {rem.Value.Minutes} 分"
                : "\n超时自动关灯：未开启";
            _lblRuntime.Text = onText + remText;
        }
        else
        {
            _lblRuntime.Text = "本次已亮：未计时（关灯状态）";
        }
    }

    private void UpdateDailyInputsEnabled()
    {
        bool enabled = _chkDailyOff.Checked;
        _numDailyHour.Enabled = enabled;
        _numDailyMinute.Enabled = enabled && _numDailyHour.Value < 24;
    }

    public void RefreshFromService(bool includeRegistry = true)
    {
        _updatingUi = true;
        try
        {
            var cfg = _service.Config;

            _lblConnBadge.Text = _service.DeviceConnected ? "● USB 已连接" : "● USB 未连接";
            _lblConnBadge.ForeColor = _service.DeviceConnected ? Color.FromArgb(72, 224, 146) : Color.FromArgb(242, 108, 108);

            _lblLampStatus.Text = _service.LampOn
                ? "当前状态：开灯中"
                : (_service.AutoOffPendingRestore ? "当前状态：已关灯（解锁/亮屏自动恢复）" : "当前状态：已关灯");
            _lblLampStatus.ForeColor = _service.LampOn ? AccentGold : TextSecondary;

            RefreshRuntimeLabel();

            _btnTogglePower.Enabled = !_service.PowerOpInFlight;
            _btnTogglePower.Text = _service.PowerOpInFlight
                ? "切换中..."
                : (_service.LampOn ? "立即关灯" : "立即开灯");
            _btnTogglePower.BackColor = _service.LampOn ? Color.FromArgb(242, 108, 108) : AccentCyan;
            _btnCalibrate.Text = _service.LampOn ? "校准为「已关灯」" : "校准为「已开灯」";

            if (!_sldBrightness.IsDragging)
            {
                _sldBrightness.Value = cfg.DefaultBrightness;
                _lblBrightnessVal.Text = $"{cfg.DefaultBrightness}%";
            }
            if (!_sldColorTemp.IsDragging)
            {
                _sldColorTemp.Value = cfg.DefaultColorTemp;
                _lblColorTempVal.Text = FormatColorTemp(cfg.DefaultColorTemp);
            }

            _chkLockAutoOff.Checked = cfg.LockScreenAutoOffEnabled;
            _chkMaxHours.Checked = cfg.MaxOnHoursEnabled;
            if (!_numMaxHours.ContainsFocus)
            {
                _numMaxHours.Value = cfg.MaxOnHours;
            }
            _numMaxHours.Enabled = cfg.MaxOnHoursEnabled;

            _chkDailyOff.Checked = cfg.DailyOffEnabled;
            if (!_numDailyHour.ContainsFocus)
            {
                _numDailyHour.Value = cfg.DailyOffHour;
            }
            if (!_numDailyMinute.ContainsFocus)
            {
                _numDailyMinute.Value = cfg.DailyOffMinute;
            }
            UpdateDailyInputsEnabled();

            if (includeRegistry)
            {
                _chkAutoStart.Checked = ConfigStore.IsAutoStartEnabled();
            }

            var logs = _service.GetLogs();
            if (_lstLogs.Items.Count != logs.Count || (logs.Count > 0 && _lstLogs.Items[0]?.ToString() != logs[0]))
            {
                _lstLogs.BeginUpdate();
                _lstLogs.Items.Clear();
                foreach (var line in logs)
                {
                    _lstLogs.Items.Add(line);
                }
                _lstLogs.EndUpdate();
            }
        }
        finally
        {
            _updatingUi = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _service.StateChanged -= OnServiceStateChanged;
            _service.RuntimeTick -= OnServiceRuntimeTick;
        }
        base.Dispose(disposing);
    }
}

public enum SmoothSliderMode
{
    Brightness,
    ColorTemp
}

/// <summary>
/// 自绘抗锯齿无级滑块：支持点击任意位置直达、按住顺滑拖动、鼠标滚轮微调与键盘方向键微调。
/// </summary>
public sealed class SmoothSlider : Control
{
    private const int PadX = 11;
    private int _minimum;
    private int _maximum = 100;
    private int _value = 50;
    private bool _hovered;

    public event EventHandler? ValueChanged;
    public event EventHandler? DragFinished;

    public SmoothSlider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        Cursor = Cursors.Hand;
        BackColor = Color.FromArgb(26, 31, 42);
    }

    public SmoothSliderMode Mode { get; set; } = SmoothSliderMode.Brightness;
    public bool IsDragging { get; private set; }

    public int Minimum
    {
        get => _minimum;
        set { _minimum = value; Invalidate(); }
    }

    public int Maximum
    {
        get => _maximum;
        set { _maximum = value; Invalidate(); }
    }

    public int Value
    {
        get => _value;
        set
        {
            int clamped = Math.Clamp(value, _minimum, _maximum);
            if (clamped == _value) return;
            _value = clamped;
            Invalidate();
            ValueChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hovered = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hovered = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            Focus();
            IsDragging = true;
            Capture = true;
            SetValueFromX(e.X);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (IsDragging)
        {
            SetValueFromX(e.X);
        }
        base.OnMouseMove(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (IsDragging && e.Button == MouseButtons.Left)
        {
            IsDragging = false;
            Capture = false;
            Invalidate();
            DragFinished?.Invoke(this, EventArgs.Empty);
        }
        base.OnMouseUp(e);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        int delta = e.Delta > 0 ? 2 : -2;
        Value += delta;
        DragFinished?.Invoke(this, EventArgs.Empty);
        base.OnMouseWheel(e);
    }

    protected override bool IsInputKey(Keys keyData)
    {
        return keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Left or Keys.Down) { Value -= 1; DragFinished?.Invoke(this, EventArgs.Empty); }
        else if (e.KeyCode is Keys.Right or Keys.Up) { Value += 1; DragFinished?.Invoke(this, EventArgs.Empty); }
        base.OnKeyDown(e);
    }

    private void SetValueFromX(int mouseX)
    {
        float trackW = Math.Max(1f, Width - PadX * 2);
        float ratio = Math.Clamp((mouseX - PadX) / trackW, 0f, 1f);
        int target = (int)Math.Round(_minimum + ratio * (_maximum - _minimum));
        Value = target;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(BackColor);

        int trackH = 8;
        int trackY = (Height - trackH) / 2;
        int trackW = Math.Max(10, Width - PadX * 2);
        var trackRect = new RectangleF(PadX, trackY, trackW, trackH);

        float ratio = _maximum > _minimum ? (float)(_value - _minimum) / (_maximum - _minimum) : 0f;
        float thumbX = PadX + ratio * trackW;

        using (var trackPath = CreateCapsule(trackRect))
        {
            if (Mode == SmoothSliderMode.ColorTemp)
            {
                // 6000K 冷白 -> 4500K 柔白 -> 3000K 暖黄（与官方网页驱动方向一致）
                using var grad = new LinearGradientBrush(trackRect, Color.FromArgb(164, 224, 255), Color.FromArgb(255, 174, 66), LinearGradientMode.Horizontal);
                grad.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { Color.FromArgb(164, 224, 255), Color.FromArgb(255, 248, 232), Color.FromArgb(255, 174, 66) },
                    Positions = new[] { 0f, 0.48f, 1f }
                };
                g.FillPath(grad, trackPath);
            }
            else
            {
                using var bgBrush = new SolidBrush(Color.FromArgb(44, 52, 68));
                g.FillPath(bgBrush, trackPath);

                float fillW = Math.Max(trackH, ratio * trackW);
                if (ratio > 0f)
                {
                    var fillRect = new RectangleF(PadX, trackY, Math.Min(trackW, fillW), trackH);
                    using var fillPath = CreateCapsule(fillRect);
                    using var fillGrad = new LinearGradientBrush(trackRect, Color.FromArgb(245, 168, 52), Color.FromArgb(255, 238, 168), LinearGradientMode.Horizontal);
                    g.FillPath(fillGrad, fillPath);
                }
            }
        }

        // 悬停或拖动时渲染外发光环
        float thumbR = (IsDragging || _hovered) ? 9f : 7.5f;
        if (IsDragging || _hovered)
        {
            Color haloColor = Mode == SmoothSliderMode.Brightness
                ? Color.FromArgb(65, 255, 204, 88)
                : Color.FromArgb(65, 0, 228, 236);
            using var haloBrush = new SolidBrush(haloColor);
            g.FillEllipse(haloBrush, thumbX - thumbR - 3.5f, Height / 2f - thumbR - 3.5f, (thumbR + 3.5f) * 2, (thumbR + 3.5f) * 2);
        }

        using (var thumbBrush = new SolidBrush(Color.FromArgb(248, 250, 255)))
        using (var thumbPen = new Pen(Mode == SmoothSliderMode.Brightness ? Color.FromArgb(255, 198, 76) : Color.FromArgb(0, 228, 236), 2f))
        {
            g.FillEllipse(thumbBrush, thumbX - thumbR, Height / 2f - thumbR, thumbR * 2, thumbR * 2);
            g.DrawEllipse(thumbPen, thumbX - thumbR, Height / 2f - thumbR, thumbR * 2, thumbR * 2);
        }
    }

    private static GraphicsPath CreateCapsule(RectangleF rect)
    {
        float d = rect.Height;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 90, 180);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 180);
        path.CloseFigure();
        return path;
    }
}
