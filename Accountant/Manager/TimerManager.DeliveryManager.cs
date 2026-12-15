using System;
using Accountant.Classes;
using Accountant.Gui.Timer;
using Accountant.Timers;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace Accountant.Manager;

public partial class TimerManager
{
    private sealed unsafe class DeliveryManager : ITimerManager
    {
        public ConfigFlags RequiredFlags
            => ConfigFlags.Enabled | ConfigFlags.CustomDelivery;

        private bool     _state;

        private readonly TaskTimers _tasks;
        private readonly Poll       _poll;

        public DeliveryManager(TaskTimers tasks)
        {
            _tasks = tasks;
            _poll  = new Poll(3779, "老主顧交易次數", "老主顧交易次數（SatisfactionSupplyManager）：老主顧交易次數計時器不更新", UpdateDeliveries);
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
            WhenStarted(() => Dalamud.Framework.Update += OnFrameworkDelivery);
            _state                   =  true;
        }

        private void Disable()
        {
            if (!_state)
                return;

            WhenStarted(() => Dalamud.Framework.Update -= OnFrameworkDelivery);
            _state                   =  false;
        }

        public void Dispose()
            => Disable();

        private void UpdateDeliveries()
        {
            if (Dalamud.Objects.LocalPlayer is not { } p)
                return;

            var allowances = Delivery.AllowanceCap - SatisfactionSupplyManager.Instance()->GetUsedAllowances();
            if (allowances is < 0 or > Delivery.AllowanceCap)
                return;

            var player = PlayerInfo.FromLocalPlayer(p);

            if (_tasks!.AddOrUpdateDeliveries(player, allowances))
                _tasks.Save(player);
        }

        private void OnFrameworkDelivery(IFramework _)
            => _poll.Tick();
    }
}

public partial class TimerManager
{ }
