using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class FormattingTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(1024L * 1024 * 1024, "1 GB")]
    [InlineData(1024L * 1024 * 1024 * 1024, "1 TB")]
    [InlineData(1024L * 1024 * 1024 * 1024 * 1024, "1 PB")]
    public void Size_formats_all_units(long bytes, string expected) =>
        Assert.Equal(expected, Formatting.Size(bytes));

    [Fact]
    public void Size_negative_is_zero() => Assert.Equal("0 B", Formatting.Size(-1));

    [Theory]
    [InlineData(0, 0, 0, "00:00:00")]
    [InlineData(1, 2, 3, "01:02:03")]
    [InlineData(25, 0, 0, "25:00:00")]
    [InlineData(100, 30, 5, "100:30:05")]
    public void Duration_keeps_full_hours(int hours, int minutes, int seconds, string expected) =>
        Assert.Equal(expected, Formatting.Duration(new TimeSpan(hours, minutes, seconds)));

    [Fact]
    public void Percent_guards_zero_total()
    {
        Assert.Equal("0.0%", Formatting.Percent(0, 0));
        Assert.Equal("50.0%", Formatting.Percent(1, 2));
        Assert.Equal("100.0%", Formatting.Percent(5, 5));
        Assert.Equal("100.0%", Formatting.Percent(6, 5));
    }
}
