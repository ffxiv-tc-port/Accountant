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

        private readonly TaskTimers _tasks;
        private readonly Poll       _poll;

        public TribeManager(TaskTimers tasks)
        {
            _tasks = tasks;
            _poll  = new Poll(5535, "部族任務次數", "部族任務次數（QuestManager）：部族任務次數計時器不更新", UpdateTribes);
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
            => _poll.Tick();
    }
}
