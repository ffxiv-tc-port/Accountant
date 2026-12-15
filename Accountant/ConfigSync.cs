using System;
using System.IO;
using Accountant.Gui.Timer;
using Accountant.Manager;
using Accountant.Timers;
using Accountant.Util;
using Dalamud.Plugin.Services;

namespace Accountant;

public class ConfigSync : IDisposable
{
    private readonly TimerManager        _manager;
    private readonly TimerWindow         _window;
    private readonly DemolitionManager   _demoManager;
    private readonly ReloadGate          _configReload = new("the plugin configuration");
    private readonly ExternalChangeWatch _watch;

    public ConfigSync(TimerManager manager, TimerWindow window, DemolitionManager demoManager)
    {
        _manager                  =  manager;
        _window                   =  window;
        _demoManager              =  demoManager;
        ReloadGate.PluginDisposed =  false;

        // Dalamud 每次取 ConfigFile 都新建 FileInfo；路徑＝設定目錄＋插件名，插件存活期間不變。
        var configFilePath = Dalamud.PluginInterface.ConfigFile.FullName;
        _watch = new ExternalChangeWatch(128,
            new("the plugin configuration", () => File.GetLastWriteTimeUtc(configFilePath), () => Accountant.Config.LastChangeTime,
                ReloadConfigAsync),
            TimersFolder(manager.AirshipTimers),
            TimersFolder(manager.PlotCropTimers),
            TimersFolder(manager.PrivateCropTimers),
            TimersFolder(manager.RetainerTimers),
            TimersFolder(manager.SubmersibleTimers),
            TimersFolder(manager.TaskTimers),
            TimersFolder(manager.WheelTimers),
            new("the free company data", FreeCompanyStorage.GetWriteTimeForCheck, () => manager.CompanyStorage.LastChangeTime,
                () => manager.CompanyStorage.ReloadAsync(window.ResetCache)),
            new("the demolition tracking data", demoManager.GetWriteTime, () => demoManager.LastChangeTime, ReloadDemolitionAsync));
        Dalamud.Framework.Update += OnFramework;
    }

    private void OnFramework(IFramework _)
    {
        var timer = SlowFrameLog.Start();
        _watch.Tick();
        SlowFrameLog.Check(timer, nameof(ConfigSync), "檢查設定與計時檔有沒有被外部改過");
    }

    // Same rationale as TimersBase.ReloadAsync(): AccountantConfiguration.Load() goes through
    // IDalamudPluginInterface.GetPluginConfig() (file read + JSON parse, occasionally a SavePluginConfig()
    // write-back if defaults were missing) - none of that touches Dalamud's UI or native game memory,
    // so it is safe to run off the framework thread. Only the publish step (swapping in the newly loaded
    // config and notifying dependents) runs on the framework thread.
    private void ReloadConfigAsync()
    {
        var before = Accountant.Config.LastChangeTime;
        _configReload.Run(AccountantConfiguration.Load, config =>
        {
            // 讀檔途中自己又存過：檔案已經是記憶體這一份，讀到的舊版不要。
            if (Accountant.Config.LastChangeTime != before)
                return;

            Accountant.Config = config;
            _manager.CheckSettings();
            _window.ResetCache();
            Dalamud.Log.Verbose("Reloaded Config due to external changes.");
        });
    }

    private void ReloadDemolitionAsync()
        => _demoManager.ReloadAsync(() =>
        {
            Dalamud.Log.Verbose("Reloaded {Timer:l} due to external changes.", typeof(DemolitionManager));
            _window.ResetCache();
        });

    private static ExternalChangeWatch.Source TimersFolder<T1, T2>(TimersBase<T1, T2> timer) where T1 : struct, ITimerIdentifier
        => new($"the {typeof(T2).Name} folder", () => NewestWrite(timer.FolderForCheck()), () => timer.FileChangeTime, () =>
        {
            timer.ReloadAsync();
            Dalamud.Log.Verbose("Reloaded {Timer:l} due to external changes.", typeof(T2).Name);
        });

    // 資料夾的時間戳在檔案增刪時推進，既有檔被改寫只推進檔案自己的 ⇒ 兩邊取較新的。
    private static DateTime NewestWrite(DirectoryInfo dir)
    {
        var folder = dir.LastWriteTimeUtc;
        var json   = JsonFolderScan.NewestJsonWrite(dir.FullName);
        return json > folder ? json : folder;
    }

    public void Dispose()
    {
        Dalamud.Framework.Update  -= OnFramework;
        ReloadGate.PluginDisposed =  true;
        _watch.Dispose();
    }
}
