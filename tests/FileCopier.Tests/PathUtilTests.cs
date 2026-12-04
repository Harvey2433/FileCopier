using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class PathUtilTests
{
    [Fact]
    public void NormalizeDirectory_adds_trailing_separator()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fc-normalize");
        var normalized = PathUtil.NormalizeDirectory(dir);

        Assert.EndsWith(Path.DirectorySeparatorChar.ToString(), normalized);
        Assert.Equal(dir.TrimEnd(Path.DirectorySeparatorChar), normalized.TrimEnd(Path.DirectorySeparatorChar));
    }

    [Fact]
    public void NormalizeDirectory_keeps_drive_root()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        Assert.Equal(PathUtil.WithTrailingSeparator(root), PathUtil.NormalizeDirectory(root));
    }

    [Fact]
    public void IsUnderOrEqual_handles_prefixes_correctly()
    {
        var parent = Path.Combine(Path.GetTempPath(), "fc-parent");
        var child = Path.Combine(parent, "child");
        var siblingWithSamePrefix = parent + "-sibling";

        Assert.True(PathUtil.IsUnderOrEqual(child, parent));
        Assert.True(PathUtil.IsUnderOrEqual(parent, parent));
        Assert.False(PathUtil.IsUnderOrEqual(siblingWithSamePrefix, parent));
    }

    [Fact]
    public void AreSame_ignores_trailing_separator_and_case()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fc-same");
        Assert.True(PathUtil.AreSame(dir + Path.DirectorySeparatorChar, dir));
        Assert.True(PathUtil.AreSame(dir.ToUpperInvariant(), dir.ToLowerInvariant()));
    }
}
