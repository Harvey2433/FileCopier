using System.Text;

namespace FileCopier;

/// <summary>控制台输出/颜色/暂停/进度行的统一入口，重定向时自动退化为纯文本。</summary>
public static class ConsoleUi
{
    private static readonly object Sync = new();
    private static bool _color;
    private static int _progressCells;

    public static void Initialize(bool noColor)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            // 某些宿主不允许改编码；保持默认即可。
        }

        _color = !noColor && !Console.IsOutputRedirected;
    }

    public static void Line(string text = "", ConsoleColor? color = null)
    {
        lock (Sync)
        {
            ClearProgressCore();
            WriteCore(text, color);
            Console.WriteLine();
        }
    }

    public static void Info(string text) => Line(text);

    public static void Success(string text) => Line(text, ConsoleColor.Green);

    public static void Warning(string text) => Line(text, ConsoleColor.Yellow);

    public static void Error(string text) => Line(text, ConsoleColor.Red);

    public static void Dim(string text) => Line(text, ConsoleColor.DarkGray);

    public static void Title(string text)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            Console.Title = text;
        }
        catch (IOException)
        {
            // 没有控制台时忽略。
        }
    }

    /// <summary>在单行内刷新进度（仅在非重定向时生效）。按显示宽度截断，避免 CJK 字符导致换行/残影。</summary>
    public static void Progress(string text)
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        lock (Sync)
        {
            var maxCells = Math.Max(20, GetWindowWidth() - 1);
            var clipped = TruncateToWidth(text, maxCells);
            var cells = DisplayWidth(clipped);
            var clearCells = Math.Max(cells, _progressCells);

            Console.Write('\r');
            Console.Write(clipped);
            if (clearCells > cells)
            {
                Console.Write(new string(' ', clearCells - cells));
            }

            _progressCells = cells;
        }
    }

    public static void EndProgress()
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        lock (Sync)
        {
            ClearProgressCore();
        }
    }

    private static void ClearProgressCore()
    {
        if (Console.IsOutputRedirected || _progressCells == 0)
        {
            return;
        }

        Console.Write('\r');
        Console.Write(new string(' ', _progressCells));
        Console.Write('\r');
        _progressCells = 0;
    }

    private static int GetWindowWidth()
    {
        try
        {
            var width = Console.WindowWidth;
            return width > 0 ? width : 120;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or ArgumentOutOfRangeException)
        {
            return 120;
        }
    }

    internal static int DisplayWidth(string text)
    {
        var width = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            width += RuneWidth(rune);
        }

        return width;
    }

    internal static string TruncateToWidth(string text, int maxCells)
    {
        if (maxCells <= 0)
        {
            return string.Empty;
        }

        var width = 0;
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            var runeWidth = RuneWidth(rune);
            if (width + runeWidth > maxCells)
            {
                break;
            }

            builder.Append(rune.ToString());
            width += runeWidth;
        }

        return builder.ToString();
    }

    private static int RuneWidth(Rune rune)
    {
        var value = rune.Value;
        if (value == 0 || value < 32 || (value >= 0x7F && value < 0xA0))
        {
            return 0;
        }

        return IsWide(value) ? 2 : 1;
    }

    private static bool IsWide(int value) =>
        value is >= 0x1100 and <= 0x115F
            or >= 0x2E80 and <= 0xA4CF
            or >= 0xA960 and <= 0xA97F
            or >= 0xAC00 and <= 0xD7A3
            or >= 0xF900 and <= 0xFAFF
            or >= 0xFE10 and <= 0xFE19
            or >= 0xFE30 and <= 0xFE6F
            or >= 0xFF00 and <= 0xFF60
            or >= 0xFFE0 and <= 0xFFE6
            or >= 0x1F300 and <= 0x1FAFF
            or >= 0x20000 and <= 0x3FFFD;

    public static void Pause(string message = "按下回车以退出")
    {
        if (Console.IsInputRedirected)
        {
            return;
        }

        Console.WriteLine();
        Console.WriteLine(message);
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key is ConsoleKey.Enter or ConsoleKey.Escape)
                {
                    return;
                }
            }
        }
        catch (InvalidOperationException)
        {
            // 没有可读控制台时直接返回。
        }
    }

    private static void WriteCore(string text, ConsoleColor? color)
    {
        if (!_color || color is null)
        {
            Console.Write(text);
            return;
        }

        var previous = Console.ForegroundColor;
        try
        {
            Console.ForegroundColor = color.Value;
            Console.Write(text);
        }
        finally
        {
            Console.ForegroundColor = previous;
        }
    }
}
