using Accountant.Util;
using System;
using Accountant.Classes;
using Accountant.Gui.Timer;
using Accountant.Timers;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Accountant.Manager;

public partial class TimerManager
{
    private sealed class TribeManager : ITimerManager
    {
        public ConfigFlags RequiredFlags
            => ConfigFlags.Enabled | ConfigFlags.Tribes;

        private bool     _state;
        private DateTime _nextTribeCheck = DateTime.MinValue;
        private bool     _nextTribeCheckFailureReported;

        private readonly TaskTimers _tasks;

        public TribeManager(TaskTimers tasks)
        {
            _tasks = tasks;
            SetState();
        }

        public TimerWindow.BaseCache CreateCache(TimerWindow window)
            => throw new NotImplementedException();

        public void SetState()
        {
            if (Accountant.Config.Flags.Check(RequiredFlags))
                Enable();
            else
                Disable();
        }

        private void Enable()
        {
            if (_state)
                return;

            _tasks.Reload();
            WhenStarted(() => Dalamud.Framework.Update += OnFrameworkTribe);
            _state                   =  true;
        }

        private void Disable()
        {
            if (!_state)
                return;

            WhenStarted(() => Dalamud.Framework.Update -= OnFrameworkTribe);
            _state                   =  false;
        }

        public void Dispose()
            => Disable();

        private unsafe void UpdateTribes()
        {
            if (Dalamud.Objects.LocalPlayer is not { } p)
                return;

            var allowances = (int) QuestManager.Instance()->GetBeastTribeAllowance();
            if (allowances is < 0 or > Tribe.AllowanceCap)
                return;

            var player = PlayerInfo.FromLocalPlayer(p);

            if (_tasks!.AddOrUpdateTribes(player, allowances))
                _tasks.Save(player);
        }

        private void OnFrameworkTribe(IFramework _)
        {
            var now = DateTime.UtcNow;
            if (_nextTribeCheck > now)
                return;

            _nextTribeCheck = now.AddMilliseconds(5535);
            var timer = SlowFrameLog.Start();
            try
            {
                UpdateTribes();
            }
            catch (Exception ex)
            {
                NoteRuntimeFailure(ref _nextTribeCheckFailureReported, "部族任務次數（QuestManager）：部族任務次數計時器不更新", ex);
            }

            SlowFrameLog.Check(timer, nameof(TimerManager), "部族任務次數");
        }
    }
}
