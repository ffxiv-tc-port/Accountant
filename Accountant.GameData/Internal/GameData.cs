using System;
using System.Collections.Generic;
using System.Linq;
using Accountant.Data;
using Accountant.Enums;
using Accountant.Structs;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Accountant.Internal;

internal class GameData : IGameData
{
    public const   int                       CurrentVersion = 3;
    private static Crops?                    _crops;
    private static Wheels?                   _wheels;
    private static Maps?                     _maps;
    private static Plots?                    _plots;
    private static Dictionary<uint, string>? _worldNames;
    private static Dictionary<uint, byte>?   _worldCactpotHours;
    private static Dictionary<string, uint>? _worldIds;
    private static FreeCompanyTracker?       _fcTracker;
    private static int                       _subscribers;

    public bool Valid { get; private set; } = true;

    public int Version
        => CurrentVersion;

    private static InvalidOperationException NotReadyException()
        => new("Accessing Accountant.GameData before Initialize.");

    public (CropData Data, string Name) FindCrop(uint itemId)
        => _crops?.Find(itemId) ?? throw NotReadyException();

    public CropData FindCrop(string name)
        => _crops?.Find(name) ?? throw NotReadyException();

    public (Item Item, string Name, byte Grade) FindWheel(uint itemId)
        => _wheels?.Find(itemId) ?? throw NotReadyException();

    public (Item Item, string Name, byte Grade) FindWheel(string name)
        => _wheels?.Find(name) ?? throw NotReadyException();

    public Item? FindMap(uint itemId)
        => _maps == null ? throw NotReadyException() : _maps.Find(itemId);

    public int GetNumWards(InternalHousingZone zone = InternalHousingZone.Mist)
        => _plots?.GetNumWards(zone) ?? throw NotReadyException();

    public int GetNumPlots(InternalHousingZone zone = InternalHousingZone.Mist)
        => _plots?.GetNumPlots(zone) ?? throw NotReadyException();

    public PlotSize GetPlotSize(InternalHousingZone zone, ushort plot)
        => _plots?.GetSize(zone, plot) ?? throw NotReadyException();

    public IEnumerable<(string Name, uint Id)> Worlds()
        => _worldNames!.Select(w => (w.Value, w.Key));

    public bool IsValidWorldId(uint id)
        => _worldNames!.ContainsKey(id);

    public string GetWorldName(uint id)
        => _worldNames!.TryGetValue(id, out var ret)
            ? ret
            : $"Unknown World {id}";

    public string GetWorldName(IPlayerCharacter player)
        => GetWorldName(player.HomeWorld.RowId);

    public uint GetWorldId(string worldName)
        => _worldIds!.TryGetValue(worldName, out var ret)
            ? ret
            : throw new ArgumentOutOfRangeException($"{worldName} is not a valid world id.");

    public bool TryGetWorldId(string? worldName, out uint id)
    {
        id = 0;
        return !string.IsNullOrEmpty(worldName) && _worldIds != null && _worldIds.TryGetValue(worldName, out id);
    }

    public byte GetJumboCactpotResetHour(uint worldId)
        => _worldCactpotHours!.TryGetValue(worldId, out var ret)
            ? ret
            : throw new ArgumentOutOfRangeException($"{worldId} is not a valid world id.");

    // 載入時讀遊戲表失敗而停用的項目（說明文字）。只在建構時寫入。
    internal static readonly List<string> LoadFailures = [];

    // 每一類資料各自接例外：讀表失敗只停那一類（換成空的替代品），不讓插件建構子擲例外、整個載不起來。
    public GameData(IPluginLog log, IGameGui gui, IClientState state, IObjectTable objects, IFramework framework, IDataManager data)
    {
        _fcTracker ??= new FreeCompanyTracker(log, state, objects, framework);
        _crops     ??= LoadOrEmpty(log, "作物資料（Item 表）：作物計時器不更新", () => new Crops(log, data), Crops.Empty);
        _wheels    ??= LoadOrEmpty(log, "乙太轉輪資料（Item 表）：乙太轉輪計時器不更新", () => new Wheels(data), Wheels.Empty);
        _maps      ??= LoadOrEmpty(log, "寶物地圖資料（Item 表）：寶物地圖計時器不更新", () => new Maps(log, data), Maps.Empty);
        _plots     ??= LoadOrEmpty(log, "房屋區劃資料（HousingLandSet 表）：作物計時器與房屋拆除追蹤停用", () => new Plots(data), Plots.Empty);
        if (_worldNames == null)
        {
            try
            {
                SetupWorlds(log, data);
            }
            catch (Exception ex)
            {
                NoteLoadFailure(log, "伺服器清單（World 表）：各計時器讀不到存檔（檔案保留不刪）", ex);
                _worldNames        ??= [];
                _worldIds          ??= [];
                _worldCactpotHours ??= _worldNames.ToDictionary(kvp => kvp.Key, _ => (byte)12);
            }
        }

        ++_subscribers;
        Localization.Initialize(log, data, (what, ex) => NoteLoadFailure(log, what, ex));
    }

    private static T LoadOrEmpty<T>(IPluginLog log, string what, Func<T> load, Func<T> empty)
    {
        try
        {
            return load();
        }
        catch (Exception ex)
        {
            NoteLoadFailure(log, what, ex);
            return empty();
        }
    }

    private static void NoteLoadFailure(IPluginLog log, string what, Exception ex)
    {
        LoadFailures.Add(what);
        log.Error(ex, $"遊戲資料讀取失敗：{what}；其餘功能照常。");
    }

    private static void SetupWorlds(IPluginLog log, IDataManager data)
    {
        var sheet = data.GameData.GetExcelSheet<World>()!;
        var worldNames = sheet.Where(IsValid)
            .ToDictionary(w => w.RowId, w => w.Name.ExtractText());
        // 名稱重複時只留第一個（反查表），不讓 ToDictionary 擲例外。
        var worldIds = new Dictionary<string, uint>(worldNames.Count);
        foreach (var (id, name) in worldNames)
        {
            if (!worldIds.TryAdd(name, id))
                log.Warning($"World name '{name}' is used by more than one world; name lookups use world {worldIds[name]}, not {id}.");
        }

        _worldNames = worldNames;
        _worldIds   = worldIds;
        _worldCactpotHours = _worldNames.ToDictionary(kvp => kvp.Key, kvp =>
        {
            var world = sheet.GetRow(kvp.Key);
            return (byte)(world.DataCenter.RowId switch
            {
                1  => 12,
                2  => 12,
                3  => 12,
                4  => 26,
                5  => 26,
                6  => 19,
                7  => 19,
                8  => 26,
                9  => 9,
                10 => 12,
                11 => 26,
                // 台服（DataCenter 151）開獎＝當地週六 21:00＝UTC 13:00，使用者確認；與 DailyDuty 一致。
                151 => 13,
                _  => 12,
            });
        });
    }

    public (string Tag, string? Name, string? Leader) FreeCompanyInfo()
        => Valid ? _fcTracker!.FreeCompanyInfo : throw new InvalidOperationException("Trying to use disposed GameData.");

    private static bool IsValid(World world)
    {
        if (world.Name.IsEmpty)
            return false;

        if (world.DataCenter.RowId is 0)
            return false;

        if (world.IsPublic)
            return true;

        var firstByte = world.Name.Data.Span[0];
        // Non-ASCII (multi-byte UTF-8) names are localized world names, e.g. TC's
        // Chinese-named worlds, which are always real worlds despite IsPublic being false there.
        if (firstByte >= 0x80)
            return true;

        return char.IsUpper((char)firstByte);
    }

    public void Dispose()
    {
        if (!Valid)
            return;

        Valid = false;
        --_subscribers;
        if (_subscribers == 0)
            _fcTracker?.Dispose();
    }
}
