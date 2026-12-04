namespace FileCopier.Tests;

public sealed class ConsoleUiTests
{
    [Fact]
    public void Display_width_counts_cjk_as_two_cells()
    {
        Assert.Equal(3, ConsoleUi.DisplayWidth("abc"));
        Assert.Equal(6, ConsoleUi.DisplayWidth("已复制"));
        Assert.Equal(4, ConsoleUi.DisplayWidth("ab已"));
    }

    [Fact]
    public void Truncate_to_width_never_splits_a_wide_character()
    {
        const string text = "ab已复制";

        Assert.Equal("ab", ConsoleUi.TruncateToWidth(text, 3));
        Assert.Equal("ab已", ConsoleUi.TruncateToWidth(text, 4));
        Assert.Equal("ab已复", ConsoleUi.TruncateToWidth(text, 6));
    }
}
