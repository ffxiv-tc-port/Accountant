using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Accountant.Data;

public class Maps
{
    private readonly Dictionary<uint, Item> _idToItem;

    internal Item? Find(uint itemId)
        => _idToItem.TryGetValue(itemId, out var item) ? item : null;

    private static readonly uint[] MapItemIds =
    [
        12241, 6691, 12243, 17835, 17836, 26744, 6689, 6688, 6692, 19770, 6690, 12242,
        26745, 33328, 24794, 7884, 8156, 9900, 36611, 36612, 39591, 43556, 43557, 46185,
    ];

    // 表裡找不到的編號略過並記一行，不讓整個插件載不起來。
    internal Maps(IPluginLog log, IDataManager gameData)
    {
        var items = gameData.GetExcelSheet<Item>()!;
        _idToItem = new Dictionary<uint, Item>(MapItemIds.Length);
        foreach (var id in MapItemIds)
        {
            if (items.TryGetRow(id, out var item))
                _idToItem[id] = item;
            else
                log.Warning($"Treasure map item {id} not found in the Item sheet; skipped.");
        }
    }

    private Maps()
        => _idToItem = [];

    internal static Maps Empty()
        => new();
}
