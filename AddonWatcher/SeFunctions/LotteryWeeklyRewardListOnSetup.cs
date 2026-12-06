using System;
using Dalamud.Game;
using Dalamud.Plugin.Services;

namespace AddonWatcher.SeFunctions;

// Function VTable[44] for everything inheriting from AtkUnitBase.
public delegate void OnAddonSetupDelegate(IntPtr a, int b, IntPtr c);

public sealed class LotteryWeeklyRewardListOnSetup : SeFunctionBase<OnAddonSetupDelegate>
{
    public LotteryWeeklyRewardListOnSetup(IPluginLog log, ISigScanner sigScanner)
        : base(log, sigScanner, "?? 89 ?? ?? ?? ?? 89 ?? ?? ?? ?? 89 ?? ?? ?? 57 48 83 ?? ?? 8B FA 48 8B ?? 48 ?? ?? ?? ?? ?? ?? BA")
    { }
}
