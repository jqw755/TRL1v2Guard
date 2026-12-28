using System.Text.Json;
using Microsoft.Win32;

namespace TRL1v2Guard;

public sealed class AppConfig
{
    public bool LockScreenAutoOffEnabled { get; set; } = true;
    public bool MaxOnHoursEnabled { get; set; } = true;
    public decimal MaxOnHours { get; set; } = 11m;
    public bool DailyOffEnabled { get; set; } = false;
    public int DailyOffHour { get; set; } = 22;
    public int DailyOffMinute { get; set; } = 0;

    // 开灯后默认应用的参数（按用户要求：亮度 100%，色温 40%）
    public int DefaultBrightness { get; set; } = 100;
    public int DefaultColorTemp { get; set; } = 40;

    // 持久化协议状态，避免重启软件后与固件去重标志冲突
    public byte LastUpdateFlag { get; set; } = 2;
    public bool LastKnownLampOn { get; set; } = true;

    public void Normalize()
    {
        MaxOnHours = Math.Clamp(MaxOnHours, 0.1m, 24m);
        DailyOffHour = Math.Clamp(DailyOffHour, 0, 24);
        DailyOffMinute = DailyOffHour == 24 ? 0 : Math.Clamp(DailyOffMinute, 0, 59);
        DefaultBrightness = Math.Clamp(DefaultBrightness, 0, 100);
        DefaultColorTemp = Math.Clamp(DefaultColorTemp, 0, 100);
        if (LastUpdateFlag != 1 && LastUpdateFlag != 2)
        {
            LastUpdateFlag = 2;
        }
    }
}

public static class ConfigStore
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRunName = "TRL1v2Guard";

    private static readonly object SaveLock = new();
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string ConfigDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TRL1v2Guard");

    public static string ConfigPath { get; } = Path.Combine(ConfigDir, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                {
                    cfg.Normalize();
                    return cfg;
                }
            }
        }
        catch
        {
            // 配置文件损坏时回退默认安全配置
        }

        var fallback = new AppConfig();
        fallback.Normalize();
        return fallback;
    }

    public static void Save(AppConfig config)
    {
        lock (SaveLock)
        {
            config.Normalize();
            try
            {
                Directory.CreateDirectory(ConfigDir);
                string json = JsonSerializer.Serialize(config, JsonOptions);
                string tempPath = ConfigPath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, ConfigPath, overwrite: true);
            }
            catch
            {
                // 避免磁盘临时不可写导致后台守护崩溃
            }
        }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            var val = key?.GetValue(AppRunName) as string;
            if (string.IsNullOrWhiteSpace(val)) return false;
            string currentExe = Environment.ProcessPath ?? Application.ExecutablePath;
            return val.Contains(currentExe, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool SetAutoStart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            if (key == null) return false;
            if (enabled)
            {
                string currentExe = Environment.ProcessPath ?? Application.ExecutablePath;
                key.SetValue(AppRunName, $"\"{currentExe}\"");
            }
            else
            {
                key.DeleteValue(AppRunName, false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }
}

