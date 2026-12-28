using TRL1v2Guard;

int passed = 0;

void AssertEqual<T>(T expected, T actual, string name)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new Exception($"[FAIL] {name}: expected={expected}, actual={actual}");
    }
    passed++;
}

// 1. HID 报文与校验和（与实机验证通过的字节逐一核对）
byte[] repPowerFlag2 = HidLightController.BuildReport(250, 2);
AssertEqual(33, repPowerFlag2.Length, "Report length");
AssertEqual("00-07-FF-5A-A5-FA-02-FF-F9", BitConverter.ToString(repPowerFlag2, 0, 9), "Power toggle flag=2");

byte[] repPowerFlag1 = HidLightController.BuildReport(250, 1);
AssertEqual("00-07-FF-5A-A5-FA-01-FF-F8", BitConverter.ToString(repPowerFlag1, 0, 9), "Power toggle flag=1");

byte[] repBright100Flag2 = HidLightController.BuildReport(100, 2);
AssertEqual("00-07-FF-5A-A5-64-02-FF-63", BitConverter.ToString(repBright100Flag2, 0, 9), "Brightness 100% flag=2");

byte[] repColor40Flag1 = HidLightController.BuildReport(148, 1);
AssertEqual("00-07-FF-5A-A5-94-01-FF-92", BitConverter.ToString(repColor40Flag1, 0, 9), "ColorTemp 40% (148) flag=1");

// 2. 色温 6000K-3000K 线性映射（0%=冷白6000K，100%=暖光3000K）
AssertEqual(6000, GuardRules.ColorTempPercentToKelvin(0), "ColorTemp 0% -> 6000K");
AssertEqual(4800, GuardRules.ColorTempPercentToKelvin(40), "ColorTemp 40% -> 4800K");
AssertEqual(4500, GuardRules.ColorTempPercentToKelvin(50), "ColorTemp 50% -> 4500K");
AssertEqual(3000, GuardRules.ColorTempPercentToKelvin(100), "ColorTemp 100% -> 3000K");
AssertEqual(50, new AppConfig().DefaultColorTemp, "DefaultColorTemp is 50%");
AssertEqual(100, new AppConfig().DefaultBrightness, "DefaultBrightness is 100%");
AssertEqual(6000, GuardRules.ColorTempPercentToKelvin(-10), "ColorTemp clamp low");
AssertEqual(3000, GuardRules.ColorTempPercentToKelvin(150), "ColorTemp clamp high");

// 3. AppConfig 边界规范化与 24:00 处理
var cfg = new AppConfig
{
    MaxOnHours = 99m,
    DailyOffHour = 24,
    DailyOffMinute = 45,
    DefaultBrightness = -5,
    DefaultColorTemp = 120,
    LastUpdateFlag = 9
};
cfg.Normalize();
AssertEqual(24m, cfg.MaxOnHours, "Normalize MaxOnHours clamp");
AssertEqual(24, cfg.DailyOffHour, "Normalize DailyOffHour 24");
AssertEqual(0, cfg.DailyOffMinute, "Normalize DailyOffMinute forced 0 at 24h");
AssertEqual(0, cfg.DefaultBrightness, "Normalize DefaultBrightness clamp");
AssertEqual(100, cfg.DefaultColorTemp, "Normalize DefaultColorTemp clamp");
AssertEqual((byte)2, cfg.LastUpdateFlag, "Normalize LastUpdateFlag fallback");

// 4. 锁屏 + 息屏防双发状态机
// 亮灯时锁屏 -> TurnOff
AssertEqual(ScreenAction.TurnOff,
    GuardRules.EvaluateScreenTransition(true, isLocked: true, isDisplayOff: false, isSuspended: false, lampOn: true, autoOffPendingRestore: false),
    "Lock while lamp ON -> TurnOff");

// 锁屏后紧接着息屏（此时 lampOn 已为 false）-> None（绝不发第二次 Toggle！）
AssertEqual(ScreenAction.None,
    GuardRules.EvaluateScreenTransition(true, isLocked: true, isDisplayOff: true, isSuspended: false, lampOn: false, autoOffPendingRestore: true),
    "DisplayOff after Lock -> None");

// 晃鼠标在锁屏界面亮屏（仍锁屏）-> None（不误开灯）
AssertEqual(ScreenAction.None,
    GuardRules.EvaluateScreenTransition(true, isLocked: true, isDisplayOff: false, isSuspended: false, lampOn: false, autoOffPendingRestore: true),
    "DisplayOn while still locked -> None");

// 解锁且亮屏且是锁屏关掉的 -> TurnOn
AssertEqual(ScreenAction.TurnOn,
    GuardRules.EvaluateScreenTransition(true, isLocked: false, isDisplayOff: false, isSuspended: false, lampOn: false, autoOffPendingRestore: true),
    "Unlock with pending restore -> TurnOn");

// 解锁但灯原本是手动/超时/定时关的（autoOffPendingRestore=false）-> None（绝不误开）
AssertEqual(ScreenAction.None,
    GuardRules.EvaluateScreenTransition(true, isLocked: false, isDisplayOff: false, isSuspended: false, lampOn: false, autoOffPendingRestore: false),
    "Unlock without pending restore -> None");

// 5. 单次最长 N 小时超时判定
var t0 = new DateTime(2026, 12, 28, 9, 0, 0);
AssertEqual(false, GuardRules.IsMaxOnHoursReached(true, true, t0, 11m, t0.AddHours(10.99)), "Before 11h");
AssertEqual(true, GuardRules.IsMaxOnHoursReached(true, true, t0, 11m, t0.AddHours(11.0)), "At 11h");
AssertEqual(false, GuardRules.IsMaxOnHoursReached(true, false, t0, 11m, t0.AddHours(12.0)), "Lamp already off");

// 6. 每日定时（含 24:00 边界与同日防重）
var midnight = new DateTime(2026, 12, 29, 0, 0, 10);
AssertEqual(true, GuardRules.IsDailyOffTriggered(true, 24, 0, midnight, null), "24:00 triggers at 00:00");
AssertEqual(false, GuardRules.IsDailyOffTriggered(true, 24, 0, midnight, midnight.Date), "24:00 deduplicates same day");
AssertEqual(false, GuardRules.IsDailyOffTriggered(false, 24, 0, midnight, null), "Disabled daily off");

Console.WriteLine($"ALL {passed} TESTS PASSED.");

