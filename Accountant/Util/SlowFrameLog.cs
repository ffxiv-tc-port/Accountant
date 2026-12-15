using System;
using System.Diagnostics;

namespace Accountant.Util;

/// <summary>
/// 框架更新處理器的單格計時：超過 <see cref="ThresholdMs"/> 就寫一行 Information，每次載入最多
/// <see cref="MaxReportsPerLoad"/> 行。只在框架執行緒上用（計數器不加鎖）。
/// </summary>
internal static class SlowFrameLog
{
    public const double ThresholdMs       = 50;
    public const int    MaxReportsPerLoad = 20;

    private static int _reported;

    public readonly struct Timer
    {
        internal readonly long     StartTicks;
        internal readonly TimeSpan StartGcPause;

        internal Timer(long startTicks, TimeSpan startGcPause)
        {
            StartTicks   = startTicks;
            StartGcPause = startGcPause;
        }
    }

    public static Timer Start()
        => new(Stopwatch.GetTimestamp(), GC.GetTotalPauseDuration());

    public static void Check(Timer timer, string handler, string detail)
    {
        if (_reported >= MaxReportsPerLoad)
            return;

        var ms = Stopwatch.GetElapsedTime(timer.StartTicks).TotalMilliseconds;
        if (ms < ThresholdMs)
            return;

        ++_reported;
        var gcPauseMs = (GC.GetTotalPauseDuration() - timer.StartGcPause).TotalMilliseconds;
        Dalamud.Log.Information(
            "[SlowFrame] {Handler:l} 這一格花了 {Ms:F1} ms（其中 GC 暫停 {GcMs:F1} ms）：{Detail:l}（本次載入第 {Count}／{Max} 筆）",
            handler, ms, gcPauseMs, detail, _reported, MaxReportsPerLoad);
    }
}
