using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Accountant.Gui.Timer;
using Accountant.Manager;
using Accountant.Timers;
using Accountant.Util;
using Dalamud.Plugin.Services;

namespace Accountant;

public class ConfigSync : IDisposable
{
    private readonly TimerManager      _manager;
    private readonly TimerWindow       _window;
    private readonly DemolitionManager _demoManager;
    private          int               _frameCounter;

    // Dalamud 每次取 ConfigFile 都新建 FileInfo；路徑＝設定目錄＋插件名，插件存活期間不變。
    private readonly string            _configFilePath;
    private readonly ReloadGate        _configReload = new("the plugin configuration");

    public ConfigSync(TimerManager manager, TimerWindow window, DemolitionManager demoManager)
    {
        _manager                  =  manager;
        _window                   =  window;
        _demoManager              =  demoManager;
        _configFilePath           =  Dalamud.PluginInterface.ConfigFile.FullName;
        ReloadGate.PluginDisposed =  false;
        Dalamud.Framework.Update  += OnFramework;
    }

    private void OnFramework(IFramework _)
    {
        var timer = SlowFrameLog.Start();
        switch (_frameCounter++ % 128)
        {
            case 0:
                if (File.GetLastWriteTimeUtc(_configFilePath) > Accountant.Config.LastChangeTime)
                    ReloadConfigAsync();

                SlowFrameLog.Check(timer, nameof(ConfigSync), "第 0 格：插件設定檔時間戳");
                break;
            case 10:
                CheckTimersFolder(10, _manager.AirshipTimers);
                break;
            case 20:
                CheckTimersFolder(20, _manager.PlotCropTimers);
                break;
            case 30:
                CheckTimersFolder(30, _manager.PrivateCropTimers);
                break;
            case 40:
                CheckTimersFolder(40, _manager.RetainerTimers);
                break;
            case 50:
                CheckTimersFolder(50, _manager.SubmersibleTimers);
                break;
            case 60:
                CheckTimersFolder(60, _manager.TaskTimers);
                break;
            case 70:
                CheckTimersFolder(70, _manager.WheelTimers);
                break;
            case 80:
                if (FreeCompanyStorage.GetWriteTimeForCheck() > _manager.CompanyStorage.LastChangeTime)
                    _manager.CompanyStorage.ReloadAsync(() => _window.ResetCache());

                SlowFrameLog.Check(timer, nameof(ConfigSync), "第 80 格：公會資料檔時間戳");
                break;
            case 90:
                if (_demoManager.GetWriteTime() > _demoManager.LastChangeTime)
                    _demoManager.ReloadAsync(() =>
                    {
                        Dalamud.Log.Verbose("Reloaded {Timer:l} due to external changes.", typeof(DemolitionManager));
                        _window.ResetCache();
                    });

                SlowFrameLog.Check(timer, nameof(ConfigSync), "第 90 格：房屋拆除紀錄檔時間戳");
                break;
        }
    }

    // Same rationale as TimersBase.ReloadAsync(): AccountantConfiguration.Load() goes through
    // IDalamudPluginInterface.GetPluginConfig() (file read + JSON parse, occasionally a SavePluginConfig()
    // write-back if defaults were missing) - none of that touches Dalamud's UI or native game memory,
    // so it is safe to run off the framework thread. Only the publish step (swapping in the newly loaded
    // config and notifying dependents) runs on the framework thread.
    private void ReloadConfigAsync()
        => _configReload.Run(AccountantConfiguration.Load, config =>
        {
            Accountant.Config = config;
            _manager.CheckSettings();
            _window.ResetCache();
            Dalamud.Log.Verbose("Reloaded Config due to external changes.");
        });

    private static void CheckTimersFolder<T1, T2>(int slot, TimersBase<T1, T2> timer) where T1 : struct, ITimerIdentifier
    {
        var start   = SlowFrameLog.Start();
        var dir     = timer.FolderForCheck();
        var statEnd = SlowFrameLog.Start();
        var scanned = false;
        var reload  = false;
        if (dir.LastWriteTimeUtc > timer.FileChangeTime)
        {
            reload = true;
        }
        else
        {
            scanned = true;
            reload  = JsonFolderScan.AnyJsonWrittenAfter(dir.FullName, timer.FileChangeTime);
        }

        if (reload)
        {
            timer.ReloadAsync();
            Dalamud.Log.Verbose("Reloaded {Timer:l} due to external changes.", typeof(T2).Name);
        }

        if (SlowFrameLog.IsSlow(start, out var ms))
        {
            var statMs = Stopwatch.GetElapsedTime(start.StartTicks, statEnd.StartTicks).TotalMilliseconds;
            SlowFrameLog.Report(start, nameof(ConfigSync), ms,
                $"第 {slot} 格：{typeof(T2).Name} 資料夾 {dir.Name}，查資料夾 {statMs:F1} ms、"
              + (scanned ? "逐檔掃描 *.json" : "資料夾時間戳已較新、未逐檔掃描")
              + (reload ? "，排入重新載入" : string.Empty));
        }
    }

    public void Dispose()
    {
        Dalamud.Framework.Update  -= OnFramework;
        ReloadGate.PluginDisposed =  true;
    }
}
