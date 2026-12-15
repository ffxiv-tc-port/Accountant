using System;
using System.IO;
using System.IO.Enumeration;

namespace Accountant.Util;

// 資料夾裡 *.json 的最新寫入時間（UTC），沒有就回 DateTime.MinValue。挑檔規則與 DirectoryInfo.EnumerateFiles("*.json") 相同，
// 但不為每個檔配 FileInfo 與路徑字串。選項照 EnumerationOptions.Compatible：不略過隱藏／系統檔、存取錯誤照樣擲。
internal static class JsonFolderScan
{
    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip   = 0,
        IgnoreInaccessible = false,
    };

    public static DateTime NewestJsonWrite(string directory)
    {
        var       newest     = DateTime.MinValue;
        using var enumerator = new JsonWriteTimeEnumerator(directory);
        while (enumerator.MoveNext())
        {
            if (enumerator.Current > newest)
                newest = enumerator.Current;
        }

        return newest;
    }

    private sealed class JsonWriteTimeEnumerator(string directory) : FileSystemEnumerator<DateTime>(directory, Options)
    {
        protected override bool ShouldIncludeEntry(ref FileSystemEntry entry)
            => !entry.IsDirectory && FileSystemName.MatchesWin32Expression("*.json", entry.FileName, ignoreCase: true);

        protected override DateTime TransformEntry(ref FileSystemEntry entry)
            => entry.LastWriteTimeUtc.UtcDateTime;
    }
}
