using System.Globalization;

namespace FileCopier.Core;

public static class Formatting
{
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Size(long bytes)
    {
        if (bytes < 0)
        {
            bytes = 0;
        }

        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < SizeUnits.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Format(CultureInfo.InvariantCulture, "{0:0.##} {1}", value, SizeUnits[unit]);
    }

    /// <summary>始终显示完整小时数，避免 TimeSpan 的 mm 分量在超过 1 小时后丢小时。</summary>
    public static string Duration(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        var hours = (long)value.TotalHours;
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", hours, value.Minutes, value.Seconds);
    }

    public static string Percent(long done, long total)
    {
        if (total <= 0)
        {
            return "0.0%";
        }

        if (done < 0)
        {
            done = 0;
        }

        if (done > total)
        {
            done = total;
        }

        return string.Format(CultureInfo.InvariantCulture, "{0:0.0}%", (double)done / total * 100);
    }
}
