using System;
using System.Linq;
using Accountant.Classes;
using Accountant.Gui.Timer;
using Accountant.ExternalIpc;
using Accountant.Timers;
using Accountant.Util;
using Dalamud.Plugin.Services;

namespace Accountant.Manager;

public partial class TimerManager
{
    private sealed class RetainerManager : ITimerManager
    {
        public ConfigFlags RequiredFlags
            => ConfigFlags.Enabled | ConfigFlags.Retainers;

        private DateTime _nextRetainerCheck     = DateTime.MinValue;
        private DateTime _nextAutoRetainerSync  = DateTime.MinValue;
        private bool     _state;
        private bool     _retainerFailureReported;
        private bool     _syncFailureReported;
        private bool     _unknownWorldReported;

        private readonly RetainerTimers     _retainers;
        private readonly AirshipTimers      _airships;
        private readonly SubmersibleTimers  _submersibles;
        private readonly FreeCompanyStorage _companies;

        public RetainerManager(RetainerTimers retainers, AirshipTimers airships, SubmersibleTimers submersibles, FreeCompanyStorage companies)
        {
            _retainers    = retainers;
            _airships     = airships;
            _submersibles = submersibles;
            _companies    = companies;
            SetState();
        }

        public TimerWindow.BaseCache CreateCache(TimerWindow window)
            => new TimerWindow.RetainerCache(window, RequiredFlags, _retainers);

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

            _retainers.Reload();
            WhenStarted(() => Dalamud.Framework.Update += OnFrameworkRetainer);
            _state                   =  true;
        }

        private void Disable()
        {
            if (!_state)
                return;

            WhenStarted(() => Dalamud.Framework.Update -= OnFrameworkRetainer);
            _state                   =  false;
        }

        public void Dispose()
            => Disable();

        private unsafe void UpdateRetainers()
        {
            if (Dalamud.Objects.LocalPlayer is not { } p)
                return;

            var manager = FFXIVClientStructs.FFXIV.Client.Game.RetainerManager.Instance();
            if (manager == null || !manager->IsReady)
                return;

            var retainerList = manager->Retainers;
            var info         = PlayerInfo.FromLocalPlayer(p);
            var count        = manager->GetRetainerCount();
            var changes      = false;

            // 只有遇到沒派探險的僱員才向 AutoRetainer 要資料：那支 IPC 每次走 JSON 來回（約 40 KB），
            // 而結果只用在 VentureId == 0 的那幾格。同一次更新最多要一次。
            AutoRetainerOfflineCharacterData? autoRetainerData = null;
            var autoRetainerQueried = false;

            for (byte i = 0; i < count; ++i)
            {
                var data = new RetainerInfo(retainerList[i]);
                if (data.VentureId == 0 && !autoRetainerQueried)
                {
                    autoRetainerQueried = true;
                    if (AutoRetainerIpc.IsReady())
                        autoRetainerData = AutoRetainerIpc.GetOfflineCharacterData(Dalamud.PlayerState.ContentId);
                }

                if (data.VentureId == 0 && autoRetainerData != null)
                {
                    var supplement = autoRetainerData.RetainerData.FirstOrDefault(r => r.Name == data.Name);
                    if (supplement is { HasVenture: true, VentureEndsAt: > 0 })
                    {
                        data.VentureId = supplement.VentureID;
                        data.Venture   = global::Accountant.Internal.Helpers.DateFromTimeStamp((uint)supplement.VentureEndsAt);
                    }
                }

                changes |= _retainers.AddOrUpdateRetainer(info, data, i);
            }

            for (var i = count; i < RetainerInfo.MaxSlots; ++i)
                changes |= _retainers.ClearRetainer(info, i);

            if (changes)
                _retainers.Save(info);
        }

        private void SyncAllCharactersFromAutoRetainer()
        {
            if (!AutoRetainerIpc.IsReady())
                return;

            foreach (var data in AutoRetainerIpc.GetRegisteredCharacterData())
            {
                if (data == null)
                    continue;

                // 用原始伺服器：本地存檔與公會對照的鍵都是原始伺服器；WorldOverride 是寫入當下正在跨服旅行的伺服器。
                if (!Accountant.GameData.TryGetWorldId(data.World, out var worldId) || worldId == 0)
                {
                    if (!_unknownWorldReported)
                    {
                        _unknownWorldReported = true;
                        Dalamud.Log.Information($"[AutoRetainer] Skipping a character whose home world '{data.World}' is not a known world (logged once).");
                    }

                    continue;
                }

                var player  = new PlayerInfo(data.Name, (ushort)worldId);
                var changed = false;
                foreach (var retainer in data.RetainerData ?? [])
                {
                    if (!retainer.HasVenture || retainer.VentureEndsAt <= 0)
                        continue;

                    changed |= _retainers.UpdateVentureFromExternal(player, retainer.Name, retainer.VentureID,
                        global::Accountant.Internal.Helpers.DateFromTimeStamp((uint)retainer.VentureEndsAt));
                }

                if (changed)
                    _retainers.Save(player);

                // Vessel names are frequently duplicated across different companies (e.g. default
                // "Submersible-1..4" names), so we only touch vessel data once we know for certain
                // which company this character belongs to - otherwise we could silently update the
                // wrong company's timers. That mapping is only learned by actually logging into a
                // character while Accountant is running.
                var scopedCompany = _companies.GetCompanyForCharacter(player);
                if (!scopedCompany.HasValue)
                    continue;

                foreach (var airship in data.OfflineAirshipData ?? [])
                {
                    if (airship.ReturnTime == 0)
                        continue;

                    var company = _airships.UpdateArrivalFromExternal(scopedCompany, airship.Name, global::Accountant.Internal.Helpers.DateFromTimeStamp(airship.ReturnTime));
                    if (company.HasValue)
                        _airships.Save(company.Value);
                }

                foreach (var submersible in data.OfflineSubmarineData ?? [])
                {
                    if (submersible.ReturnTime == 0)
                        continue;

                    var company = _submersibles.UpdateArrivalFromExternal(scopedCompany, submersible.Name, global::Accountant.Internal.Helpers.DateFromTimeStamp(submersible.ReturnTime));
                    if (company.HasValue)
                        _submersibles.Save(company.Value);
                }
            }
        }

        private void OnFrameworkRetainer(IFramework _)
        {
            // 先推進時間戳再做事：做事擲例外時不會每幀重擲，也不會中斷同一插件其他框架處理器。
            var now = DateTime.UtcNow;
            if (_nextRetainerCheck <= now)
            {
                _nextRetainerCheck = now.AddMilliseconds(5471);
                var timer = SlowFrameLog.Start();
                try
                {
                    UpdateRetainers();
                }
                catch (Exception ex)
                {
                    NoteRuntimeFailure(ref _retainerFailureReported, "僱員資料（RetainerManager）：僱員計時器不更新", ex);
                }

                SlowFrameLog.Check(timer, nameof(TimerManager), "僱員資料");
            }

            if (_nextAutoRetainerSync <= now)
            {
                _nextAutoRetainerSync = now.AddSeconds(60);
                var timer = SlowFrameLog.Start();
                try
                {
                    SyncAllCharactersFromAutoRetainer();
                }
                catch (Exception ex)
                {
                    NoteRuntimeFailure(ref _syncFailureReported, "從 AutoRetainer 同步其他角色的僱員與潛水艇時間：這項同步停用", ex);
                }

                SlowFrameLog.Check(timer, nameof(TimerManager), "從 AutoRetainer 同步其他角色");
            }
        }
    }
}
