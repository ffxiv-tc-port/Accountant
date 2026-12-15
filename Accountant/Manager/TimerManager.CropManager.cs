using System;
using System.Collections.Generic;
using System.Linq;
using Accountant.Enums;
using Accountant.Gui.Timer;
using Accountant.Structs;
using Accountant.Timers;
using AddonWatcher;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using OtterLoc.Structs;

namespace Accountant.Manager;

public partial class TimerManager
{
    private sealed class CropManager : ITimerManager
    {
        public ConfigFlags RequiredFlags
            => ConfigFlags.Enabled | ConfigFlags.Crops;

        private readonly IAddonWatcher       _watcher;
        private readonly IGameData           _gameData;

        private bool   _state;
        private string _lastPlant = string.Empty;
        private ushort _lastPatch = ushort.MaxValue;
        private ushort _lastBed   = ushort.MaxValue;

        // Fertilizing can silently fail (crop already fully fertilized), which is only
        // reported via a follow-up Talk message, so the timer update is deferred until
        // we know whether that failure message appears.
        private (CropSpotIdentification Id, uint ItemId)? _pendingFertilize;

        // 選了施肥卻取消選道具時不會有結果訊息；待決狀態過了這段時間就丟掉，
        // 免得之後任何頻道出現含關鍵字的訊息都被當成那一格的施肥結果。
        private static readonly TimeSpan PendingFertilizeTimeout = TimeSpan.FromSeconds(10);
        private DateTime _pendingFertilizeSince;
        private readonly HashSet<global::Dalamud.Game.Text.XivChatType> _loggedFertilizeChatTypes = [];

        private void ExpireStalePendingFertilize()
        {
            if (_pendingFertilize.HasValue && DateTime.UtcNow - _pendingFertilizeSince > PendingFertilizeTimeout)
            {
                _pendingFertilize = null;
                Dalamud.Log.Information("[Crop] Pending fertilize had no outcome message within 10 seconds; dropped.");
            }
        }

        // By the time the planting Yes/No confirmation shows, the game's current target has
        // already been cleared (e.g. lost while the seed-selection UI was open), so
        // IdentifyCropSpot() would fail there for target-based (House/private) spots. Captured
        // instead at the moment "Sow" is selected, while the target is still valid.
        private CropSpotIdentification? _pendingPlantSpot;

        private readonly PlotCropTimers    _plotCrops;
        private readonly PrivateCropTimers _privateCrops;

        public CropManager(PlotCropTimers plotCrops, PrivateCropTimers privateCrops)
        {
            _plotCrops    = plotCrops;
            _privateCrops = privateCrops;
            _watcher      = Accountant.Watcher;
            _gameData     = Accountant.GameData;
            SetState();
        }

        public TimerWindow.BaseCache CreateCache(TimerWindow window)
            => new TimerWindow.CropCache(window, RequiredFlags, _plotCrops, _privateCrops);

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

            _plotCrops.Reload();
            _privateCrops.Reload();
            WhenStarted(() =>
            {
                _watcher.SubscribeTalkUpdate(CheckPlant);
                _watcher.SubscribeStringSelected(SelectStringEventDetour);
                _watcher.SubscribeYesnoSelected(SelectYesnoEventDetour);
                Dalamud.Chat.ChatMessage += OnChatMessage;
            });
            _state = true;
        }

        private void Disable()
        {
            WhenStarted(() =>
            {
                Dalamud.Chat.ChatMessage -= OnChatMessage;
                _watcher.UnsubscribeYesnoSelected(SelectYesnoEventDetour);
                _watcher.UnsubscribeStringSelected(SelectStringEventDetour);
                _watcher.UnsubscribeTalkUpdate(CheckPlant);
            });
            _state = false;
        }

        public void Dispose()
            => Disable();

        private static bool IsAlreadyFertilizedMessage(SeString text)
            => text.TextValue.Contains("已經施加了足夠的肥料了");

        private static bool IsOutOfFertilizerMessage(SeString text)
            => text.TextValue.Contains("沒有肥料");

        private static bool IsFertilizeFailureMessage(SeString text)
            => IsAlreadyFertilizedMessage(text) || IsOutOfFertilizerMessage(text);

        private static bool IsFertilizeSuccessMessage(SeString text)
            => text.TextValue.Contains("施加了肥料");

        private void ApplyFertilize(CropSpotIdentification id, uint itemId)
        {
            switch (id.Type)
            {
                case CropSpotType.Apartment:
                case CropSpotType.Chambers:
                    _privateCrops.FertilizeCrop(id, itemId, DateTime.UtcNow);
                    break;
                case CropSpotType.Outdoors:
                case CropSpotType.House:
                    _plotCrops.FertilizeCrop(id, itemId, DateTime.UtcNow);
                    break;
            }
        }

        // Even when fertilizing fails outright, we already know the crop's identity from the status message
        // that preceded it - so register it (if not already tracked) without applying any fertilize-time bonus.
        // TendCrop (rather than a bare identity-only update) also gives it an approximate planted time (the tend
        // timestamp); with no time at all it displays as a bogus "already finished" (PlantTime defaults to
        // DateTime.MinValue).
        private void IdentifyOnly(CropSpotIdentification id, uint itemId)
        {
            switch (id.Type)
            {
                case CropSpotType.Apartment:
                case CropSpotType.Chambers:
                    _privateCrops.TendCrop(id, itemId, DateTime.UtcNow);
                    break;
                case CropSpotType.Outdoors:
                case CropSpotType.House:
                    _plotCrops.TendCrop(id, itemId, DateTime.UtcNow);
                    break;
            }
        }

        private void MarkAlreadyFertilized(CropSpotIdentification id)
        {
            switch (id.Type)
            {
                case CropSpotType.Apartment:
                case CropSpotType.Chambers:
                    _privateCrops.MarkAlreadyFertilized(id, DateTime.UtcNow);
                    break;
                case CropSpotType.Outdoors:
                case CropSpotType.House:
                    _plotCrops.MarkAlreadyFertilized(id, DateTime.UtcNow);
                    break;
            }
        }

        private void HandleFertilizeFailure(SeString text, CropSpotIdentification id, uint itemId)
        {
            IdentifyOnly(id, itemId);
            // "Already fully fertilized" confirms the crop is currently up to date - unlike
            // "out of fertilizer", which says nothing about the crop itself.
            if (IsAlreadyFertilizedMessage(text))
                MarkAlreadyFertilized(id);
        }

        // Flower pot fertilize outcomes (unlike outdoor garden bed ones) are not shown via the
        // Talk addon at all - only in the chat log - so they need their own separate listener.
        private void OnChatMessage(global::Dalamud.Game.Text.XivChatType type, int timestamp, ref SeString sender, ref SeString message, ref bool isHandled)
        {
            ExpireStalePendingFertilize();
            if (!_pendingFertilize.HasValue)
                return;

            // 頻道還沒在台服實機確認過，先不過濾；記下實際命中的頻道（每種一次），之後據此只收系統類頻道。
            if ((IsFertilizeFailureMessage(message) || IsFertilizeSuccessMessage(message)) && _loggedFertilizeChatTypes.Add(type))
                Dalamud.Log.Information($"[Crop] Fertilize outcome matched in chat type {type} ({(int)type}).");

            if (IsFertilizeFailureMessage(message))
            {
                var pending = _pendingFertilize.Value;
                _pendingFertilize = null;
                HandleFertilizeFailure(message, pending.Id, pending.ItemId);
            }
            else if (IsFertilizeSuccessMessage(message))
            {
                var pending = _pendingFertilize.Value;
                _pendingFertilize = null;
                ApplyFertilize(pending.Id, pending.ItemId);
            }
        }

        private void CheckPlant(IntPtr talkPtr, SeString text, SeString speaker)
        {
            ExpireStalePendingFertilize();
            if (_pendingFertilize.HasValue)
            {
                if (IsFertilizeFailureMessage(text))
                {
                    // Fertilizing failed (already fully fertilized, out of fertilizer, etc.) -
                    // don't count it, but still register the crop's identity if it wasn't tracked yet.
                    var pending = _pendingFertilize.Value;
                    _pendingFertilize = null;
                    HandleFertilizeFailure(text, pending.Id, pending.ItemId);
                }
                else if (IsFertilizeSuccessMessage(text))
                {
                    var pending = _pendingFertilize.Value;
                    _pendingFertilize = null;
                    ApplyFertilize(pending.Id, pending.ItemId);
                }
                // Otherwise this is an unrelated Talk message (e.g. ambient dialogue) - keep
                // waiting for the actual fertilize outcome instead of guessing from its absence.
            }

            if (!StringId.CropDoingWell.Match(text) && !StringId.CropBetterDays.Match(text))
                return;

            var data = StringId.PlantMatcher.Filter(text);
            _lastPlant = data.Count > 0 ? data[0] : string.Empty;
        }

        private void SetPatch(SeString description)
        {
            var data = StringId.PatchMatcher.Filter(description);
            if (data.Count == 2)
            {
                var patch = data[0][0] - '1';
                var bed   = data[1][0] - '1';
                if (patch < 3 && bed < 8)
                {
                    _lastPatch = (ushort)patch;
                    _lastBed   = (ushort)bed;
                    return;
                }
            }

            _lastPatch = ushort.MaxValue;
            _lastBed   = ushort.MaxValue;
        }

        private CropSpotIdentification IdentifyCropSpot()
        {
            static CropSpotIdentification IdentifyCropSpotPrivate(CropSpotType type)
            {
                var target = Dalamud.Targets.Target;
                if (target == null)
                    return CropSpotIdentification.Invalid;

                var ret = new CropSpotIdentification
                {
                    Type       = type,
                    PlayerName = Dalamud.PlayerState.CharacterName,
                    ServerId   = (ushort)Dalamud.PlayerState.HomeWorld.RowId,
                    Position   = target.Position,
                };
                return ret;
            }

            CropSpotIdentification IdentifyCropSpotHouse()
            {
                var target = Dalamud.Targets.Target;
                if (target == null)
                    return CropSpotIdentification.Invalid;

                var ret = new CropSpotIdentification
                {
                    Type     = CropSpotType.House,
                    ServerId = (ushort)Dalamud.PlayerState.CurrentWorld.RowId,
                    Position = target.Position,
                    Zone     = Interop.PositionInfo.Zone,
                    Ward     = (byte)Interop.PositionInfo.Ward,
                    Plot     = (byte)Interop.PositionInfo.House,
                };
                if (ret.Zone == InternalHousingZone.Unknown || ret.Ward == 0 || ret.Plot == 0)
                    return CropSpotIdentification.Invalid;

                return ret;
            }

            CropSpotIdentification IdentifyCropSpotOutdoor()
            {
                if (_lastBed == ushort.MaxValue)
                    return CropSpotIdentification.Invalid;

                var ret = new CropSpotIdentification
                {
                    Type     = CropSpotType.Outdoors,
                    ServerId = (ushort)Dalamud.PlayerState.CurrentWorld.RowId,
                    Zone     = Interop.PositionInfo.Zone,
                    Ward     = (byte)Interop.PositionInfo.Ward,
                    Plot     = Interop.PositionInfo.Plot,
                    Bed      = (byte)_lastBed,
                    Patch    = (byte)_lastPatch,
                };
                if (ret.Zone == InternalHousingZone.Unknown || ret.Ward == 0 || ret.Plot == 0 || ret.Bed > 7 || ret.Patch > 2)
                    return CropSpotIdentification.Invalid;

                return ret;
            }

            switch ((HousingZone)Dalamud.ClientState.TerritoryType)
            {
                case HousingZone.Mist:
                case HousingZone.LavenderBeds:
                case HousingZone.Goblet:
                case HousingZone.Shirogane:
                case HousingZone.Empyreum:
                    return IdentifyCropSpotOutdoor();
                case HousingZone.ChambersMist:
                case HousingZone.ChambersLavenderBeds:
                case HousingZone.ChambersGoblet:
                case HousingZone.ChambersShirogane:
                case HousingZone.ChambersEmpyreum:
                    return IdentifyCropSpotPrivate(CropSpotType.Chambers);
                case HousingZone.ApartmentMist:
                case HousingZone.ApartmentLavenderBeds:
                case HousingZone.ApartmentGoblet:
                case HousingZone.ApartmentShirogane:
                case HousingZone.ApartmentEmpyreum:
                    return IdentifyCropSpotPrivate(CropSpotType.Apartment);
                case HousingZone.CottageMist:
                case HousingZone.CottageLavenderBeds:
                case HousingZone.CottageGoblet:
                case HousingZone.CottageShirogane:
                case HousingZone.CottageEmpyreum:
                case HousingZone.CottageMinimalist:
                case HousingZone.HouseMist:
                case HousingZone.HouseLavenderBeds:
                case HousingZone.HouseGoblet:
                case HousingZone.HouseShirogane:
                case HousingZone.HouseEmpyreum:
                case HousingZone.HouseMinimalist:
                case HousingZone.MansionMist:
                case HousingZone.MansionLavenderBeds:
                case HousingZone.MansionGoblet:
                case HousingZone.MansionShirogane:
                case HousingZone.MansionEmpyreum:
                case HousingZone.MansionMinimalist:
                    return IdentifyCropSpotHouse();
                default:
                    Dalamud.Log.Error($"Housing Zone {Dalamud.ClientState.TerritoryType} should not be able to have crops.");
                    return CropSpotIdentification.Invalid;
            }
        }

        private void SelectYesnoEventDetour(IntPtr atkUnit, bool yesOrNo, SeString buttonText, SeString descriptionText)
        {
            CropData GetCropData(string text)
            {
                var ret = StringId.SeedMatcher.Filter(text);
                return ret.Count == 0
                    ? _gameData.FindCrop(0).Data
                    : _gameData.FindCrop(ret[0]);
            }

            var newText = new SeString(descriptionText.Payloads.Where(p => p is not NewLinePayload).ToList());
            var text    = newText.TextValue;
            if (text.StartsWith(StringId.DisposeCrop.Value()))
            {
                var id = IdentifyCropSpot();
                Dalamud.Log.Debug($"HarvestCrop (Yesno): yesOrNo={yesOrNo}, type={id.Type}, position={id.Position}");
                switch (id.Type)
                {
                    case CropSpotType.Apartment:
                    case CropSpotType.Chambers:
                        _privateCrops.HarvestCrop(id);
                        break;
                    case CropSpotType.Outdoors:
                    case CropSpotType.House:
                        _plotCrops.HarvestCrop(id);
                        break;
                }
            }
            else
            {
                var pendingSpot   = _pendingPlantSpot;
                _pendingPlantSpot = null;
                if (!yesOrNo)
                    return;

                var itemId = GetCropData(text).Item.RowId;
                if (itemId == 0)
                    return;

                // Prefer the spot captured when "Sow" was selected - by the time this Yes/No
                // confirmation shows, the game's current target (needed for House/private spots)
                // may already be gone.
                var id = pendingSpot ?? IdentifyCropSpot();
                switch (id.Type)
                {
                    case CropSpotType.Apartment:
                    case CropSpotType.Chambers:
                        _privateCrops.PlantCrop(id, itemId, DateTime.UtcNow);
                        break;
                    case CropSpotType.Outdoors:
                    case CropSpotType.House:
                        _plotCrops.PlantCrop(id, itemId, DateTime.UtcNow);
                        break;
                }
            }
        }

        private void HarvestCrop(SeString descriptionText)
        {
            SetPatch(descriptionText);
            var id = IdentifyCropSpot();
            Dalamud.Log.Debug($"HarvestCrop (String): type={id.Type}, position={id.Position}");
            switch (id.Type)
            {
                case CropSpotType.Apartment:
                case CropSpotType.Chambers:
                    _privateCrops.HarvestCrop(id);
                    break;
                case CropSpotType.Outdoors:
                case CropSpotType.House:
                    _plotCrops.HarvestCrop(id);
                    break;
            }
        }

        private void TendCrop(SeString descriptionText)
        {
            SetPatch(descriptionText);
            var id = IdentifyCropSpot();
            switch (id.Type)
            {
                case CropSpotType.Apartment:
                case CropSpotType.Chambers:
                    _privateCrops.TendCrop(id, _gameData.FindCrop(_lastPlant).Item.RowId, DateTime.UtcNow);
                    break;
                case CropSpotType.Outdoors:
                case CropSpotType.House:
                    _plotCrops.TendCrop(id, _gameData.FindCrop(_lastPlant).Item.RowId, DateTime.UtcNow);
                    break;
            }
        }

        private void FertilizeCrop(SeString descriptionText)
        {
            SetPatch(descriptionText);
            var id = IdentifyCropSpot();
            var itemId = _gameData.FindCrop(_lastPlant).Item.RowId;
            if (id.Type == CropSpotType.Invalid)
                return;

            // Deferred: fertilizing can fail silently, only reported by a follow-up
            // Talk message, so we do not know yet whether this actually took effect.
            _pendingFertilize      = (id, itemId);
            _pendingFertilizeSince = DateTime.UtcNow;
        }

        private void SelectStringEventDetour(IntPtr unit, int which, SeString buttonText, SeString descriptionText)
        {
            switch (which)
            {
                case 0:
                {
                    if (StringId.HarvestCrop.Match(buttonText))
                    {
                        HarvestCrop(descriptionText);
                    }
                    else if (StringId.PlantCrop.Match(buttonText))
                    {
                        SetPatch(descriptionText);
                        var spot = IdentifyCropSpot();
                        _pendingPlantSpot = spot.Type == CropSpotType.Invalid ? null : spot;
                    }
                    // In slot 0, so removal of withered crop.
                    else if (StringId.RemoveCrop.Match(buttonText))
                    {
                        SetPatch(descriptionText);
                        var id = IdentifyCropSpot();
                        switch (id.Type)
                        {
                            case CropSpotType.Apartment:
                            case CropSpotType.Chambers:
                                _privateCrops.HarvestCrop(id);
                                break;
                            case CropSpotType.Outdoors:
                            case CropSpotType.House:
                                _plotCrops.HarvestCrop(id);
                                break;
                        }
                    }
                    else if (StringId.TendCrop.Match(buttonText))
                    {
                        TendCrop(descriptionText);
                    }
                    else if (StringId.FertilizeCrop.Match(buttonText))
                    {
                        FertilizeCrop(descriptionText);
                    }

                    return;
                }
                case 1:
                {
                    if (StringId.TendCrop.Match(buttonText))
                        TendCrop(descriptionText);
                    else if (StringId.FertilizeCrop.Match(buttonText))
                        FertilizeCrop(descriptionText);
                    return;
                }
                case 2:
                {
                    if (StringId.RemoveCrop.Match(buttonText))
                        SetPatch(descriptionText);
                    return;
                }
            }
        }
    }
}
