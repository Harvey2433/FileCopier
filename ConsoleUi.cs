using System.Text;

namespace FileCopier;

/// <summary>控制台输出/颜色/暂停/进度行的统一入口，重定向时自动退化为纯文本。</summary>
public static class ConsoleUi
{
    private static readonly object Sync = new();
    private static bool _color;
    private static int _progressLength;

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

    /// <summary>在单行内刷新进度（仅在非重定向时生效）。</summary>
    public static void Progress(string text)
    {
        if (Console.IsOutputRedirected)
        {
            return;
        }

        lock (Sync)
        {
            var width = Math.Max(text.Length, _progressLength);
            Console.Write('\r');
            Console.Write(text.PadRight(width));
            _progressLength = width;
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
        if (Console.IsOutputRedirected || _progressLength == 0)
        {
            return;
        }

        Console.Write('\r');
        Console.Write(new string(' ', _progressLength));
        Console.Write('\r');
        _progressLength = 0;
    }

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
