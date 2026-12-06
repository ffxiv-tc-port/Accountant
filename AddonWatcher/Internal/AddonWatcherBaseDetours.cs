using System;
using System.Collections.Generic;
using System.Linq;
using AddonWatcher.Enums;
using AddonWatcher.Structs;
using Dalamud.Game.Text.SeStringHandling;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AtkValueType = FFXIVClientStructs.FFXIV.Component.GUI.ValueType;

namespace AddonWatcher.Internal;

internal partial class AddonWatcherBase
{
    private void LotteryWeeklyRewardListOnSetupDetour(IntPtr unit, int _, IntPtr data)
    {
        LotteryWeeklyRewardListSetupHook!.OriginalDisposeSafe(unit, _, data);
        try
        {
            _log.Verbose("LotteryWeeklyRewardList 0x{LotteryWeeklyRewardListPtr:X} setup.", (ulong)unit);
            LotteryWeeklyRewardListSetup?.Invoke(unit);
        }
        catch (Exception e)
        {
            LogDispatchFailureOnce("LotteryWeeklyRewardListSetup", e);
        }
    }

    // 原函式之前只讀文字、組好要延後送出的事件；這段整個包在 try 裡，擲例外也照樣呼叫原函式（受管理例外穿出 detour＝遊戲結束）。
    // ShouldReport 會記下去重狀態，所以文字都讀到之後才呼叫，讀取失敗的那一筆不會被當成已回報。
    private void SelectYesNoEventDetour(IntPtr atkUnit, EventType eventType, int which, IntPtr source, IntPtr data)
    {
        Action? deferred = null;

        if (eventType == EventType.Change && which is SelectYesNoInfo.YesButtonId or SelectYesNoInfo.NoButtonId)
        {
            try
            {
                var ptr             = (SelectYesNoInfo)atkUnit;
                var descriptionText = ptr.Description;
                var yesOrNo         = which == SelectYesNoInfo.YesButtonId;
                var buttonText      = yesOrNo ? ptr.YesText : ptr.NoText;
                if (ShouldReport(atkUnit, which))
                    deferred = () =>
                    {
                        _log.Verbose("{YesOrNo}-Button {ButtonText} selected on 0x{SelectYesnoPtr:X} with description {Description}.",
                            yesOrNo ? "Yes" : "No", buttonText, (ulong)atkUnit, descriptionText);
                        YesnoSelected?.Invoke(atkUnit, yesOrNo, buttonText, descriptionText);
                    };
            }
            catch (Exception e)
            {
                deferred = null;
                LogDispatchFailureOnce("SelectYesno (reading)", e);
            }
        }

        SelectYesNoHook!.OriginalDisposeSafe(atkUnit, eventType, which, source, data);
        InvokeDeferred(deferred, "SelectYesno");
    }

    // 只在遊戲主執行緒（hook 回呼）存取，不加鎖。
    private readonly HashSet<string> _dispatchFailureLogged = [];

    // 跑在遊戲主執行緒的 hook 回呼裡：訂閱者的例外穿回原生碼＝遊戲結束，所以在這裡攔下、每種只記一次。
    private void InvokeDeferred(Action? deferred, string source)
    {
        if (deferred == null)
            return;

        try
        {
            deferred();
        }
        catch (Exception e)
        {
            LogDispatchFailureOnce(source, e);
        }
    }

    private void LogDispatchFailureOnce(string source, Exception e)
    {
        if (_dispatchFailureLogged.Add(source))
            _log.Error(e, "{Source} event dispatch threw; ignored (logged once per session for this kind).", source);
    }

    private static readonly ByteString SelectStringName = new("SelectString");

    private unsafe void SelectStringEventDetour(IntPtr atkUnit, EventType eventType, int which, IntPtr source, IntPtr data)
    {
        Action? deferred = null;

        if (eventType == EventType.ListIndexChange && data != IntPtr.Zero)
        {
            try
            {
                var owner = ((PopupMenu*)atkUnit)->Owner;
                var idx   = (byte)((AtkEventData*)data)->ListItemData.SelectedIndex;
                if (owner != null && SelectStringName.EqualsNullTerminated(owner->Name))
                {
                    var ptr              = (IntPtr)owner;
                    var selectStringInfo = (SelectStringInfo) ptr;
                    var descriptionText  = selectStringInfo.Description;
                    var itemText         = selectStringInfo.ItemText(idx);
                    if (ShouldReport(ptr, idx))
                        deferred = () =>
                        {
                            _log.Verbose("String {ButtonText} ({Which}) selected on 0x{SelectStringPtr:X} with description {Description}.", itemText,
                                which, (ulong)ptr, descriptionText);
                            StringSelected?.Invoke(ptr, idx, itemText, descriptionText);
                        };
                }
            }
            catch (Exception e)
            {
                deferred = null;
                LogDispatchFailureOnce("SelectString (reading)", e);
            }
        }

        SelectStringHook!.OriginalDisposeSafe(atkUnit, eventType, which, source, data);
        InvokeDeferred(deferred, "SelectString");
    }


    private void TalkUpdateDetour(IntPtr unit, IntPtr data)
    {
        TalkUpdateHook!.OriginalDisposeSafe(unit, data);
        try
        {
            var ptr     = (TalkInfo)unit;
            var speaker = ptr.Speaker;
            var text    = ptr.Text;
            _log.Verbose("Talk at 0x{Unit:X} updated - Speaker: {Speaker}\n{Text}", (ulong)unit, speaker, text);
            TalkUpdated?.Invoke(unit, text, speaker);
        }
        catch (Exception e)
        {
            LogDispatchFailureOnce("TalkUpdated", e);
        }
    }
}
