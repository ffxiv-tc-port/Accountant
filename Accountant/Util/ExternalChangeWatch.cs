using System;
using System.Threading.Tasks;

namespace Accountant.Util;

// 定期看一組檔案有沒有被外部（例：多開的另一個實例）改過，有就重載。磁碟只在執行緒池上碰，同一時間只跑一輪。
// 執行緒契約：Tick／Dispose 只在框架執行緒呼叫；LastKnown 與 Reload 也只在那裡被呼叫，ReadWriteTime 只在執行緒池上。
// 背景只帶回「看到的最新寫入時間」，和「自己最後一次存檔」的比較留到框架執行緒才做：自己的存檔也都在框架執行緒、
// 寫完檔就推進 LastKnown，所以比較的當下，看得到的自己寫的檔一定不比 LastKnown 新。在背景比就沒有這個保證。
internal sealed class ExternalChangeWatch(int ticksBetweenPasses, params ExternalChangeWatch.Source[] sources) : IDisposable
{
    internal sealed record Source(string What, Func<DateTime> ReadWriteTime, Func<DateTime> LastKnown, Action Reload)
    {
        // 只由進行中的那一輪讀寫。
        internal string? LastFailure;
    }

    private          int               _idleTicks;
    private          Task<DateTime[]>? _pass;
    private volatile bool              _disposed;

    public void Tick()
    {
        if (_pass != null)
        {
            if (!_pass.IsCompleted)
                return;

            var seen = _pass.Result;
            _pass = null;
            for (var i = 0; i < sources.Length; ++i)
            {
                if (seen[i] > sources[i].LastKnown())
                    sources[i].Reload();
            }
        }

        if (_idleTicks++ % ticksBetweenPasses == 0)
            _pass = Task.Run(ReadWriteTimes);
    }

    // 不擲例外：讀不到的那一項留在 DateTime.MinValue（＝沒有比較新），其餘照查，下一輪再試。
    private DateTime[] ReadWriteTimes()
    {
        var seen = new DateTime[sources.Length];
        for (var i = 0; i < sources.Length && !_disposed; ++i)
        {
            var source = sources[i];
            try
            {
                seen[i]            = source.ReadWriteTime();
                source.LastFailure = null;
            }
            catch (Exception e)
            {
                // 同一種失敗只記第一次。
                var failure = $"{e.GetType().Name}: {e.Message}";
                if (failure == source.LastFailure)
                    continue;

                source.LastFailure = failure;
                Dalamud.Log.Warning(e, "Could not check {What:l} for external changes; will retry on the next check.", source.What);
            }
        }

        return seen;
    }

    // 進行中的那一輪不等它：查完手上那一項就停，結果沒有人取。
    public void Dispose()
    {
        _disposed = true;
        _pass     = null;
    }
}
