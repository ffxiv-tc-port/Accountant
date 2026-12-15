using System;
using Accountant.Classes;
using Accountant.Gui.Timer;
using Accountant.Timers;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Accountant.Manager;

public partial class TimerManager
{
    private sealed class LeveManager : ITimerManager
    {
        public ConfigFlags RequiredFlags
            => ConfigFlags.Enabled | ConfigFlags.LeveAllowances;

        private bool     _state;

        private readonly TaskTimers _tasks;
        private readonly Poll       _poll;

        public LeveManager(TaskTimers tasks)
        {
            _tasks = tasks;
            _poll  = new Poll(7931, "理符受理限額", "理符受理限額（QuestManager）：理符受理限額計時器不更新", UpdateLeves);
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
            WhenStarted(() => Dalamud.Framework.Update += OnFrameworkLeve);
            _state                   =  true;
        }

        private void Disable()
        {
            if (!_state)
                return;

            WhenStarted(() => Dalamud.Framework.Update -= OnFrameworkLeve);
            _state                   =  false;
        }

        public void Dispose()
            => Disable();

        private unsafe void UpdateLeves()
        {
            if (Dalamud.Objects.LocalPlayer is not { } p)
                return;

            var questManager = QuestManager.Instance();
            if (questManager == null)
                return;

            var leves = questManager->NumLeveAllowances;
            var player = PlayerInfo.FromLocalPlayer(p);

            if (_tasks!.AddOrUpdateLeves(player, leves))
                _tasks.Save(player);
        }

        private void OnFrameworkLeve(IFramework _)
            => _poll.Tick();
    }
}
