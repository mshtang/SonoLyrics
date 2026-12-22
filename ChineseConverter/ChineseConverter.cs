using System.Runtime.InteropServices;

// Binary interface used by Lyricify.Lyrics.Helper 0.2.1. Use Windows NLS
// instead of shipping the CHTCHSConv NuGet binary.
namespace Microsoft.International.Converters.TraditionalChineseToSimplifiedConverter;

public enum ChineseConversionDirection { SimplifiedToTraditional, TraditionalToSimplified }

public static class ChineseConverter
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LCMapStringEx(string locale, uint flags, string source, int length,
        [Out] char[] destination, int capacity, nint version, nint reserved, nint parameter);

    public static string Convert(string text, ChineseConversionDirection direction)
    {
        if (!System.OperatingSystem.IsWindows() || string.IsNullOrEmpty(text)) return text;
        uint flags = direction switch
        {
            ChineseConversionDirection.TraditionalToSimplified => 0x02000000, // LCMAP_SIMPLIFIED_CHINESE
            ChineseConversionDirection.SimplifiedToTraditional => 0x04000000, // LCMAP_TRADITIONAL_CHINESE
            _ => throw new System.ArgumentOutOfRangeException(nameof(direction))
        };
        var buffer = new char[text.Length];
        int count = LCMapStringEx("zh-CN", flags, text, text.Length, buffer, buffer.Length, 0, 0, 0);
        return count == 0 ? text : new string(buffer, 0, count);
    }
}
