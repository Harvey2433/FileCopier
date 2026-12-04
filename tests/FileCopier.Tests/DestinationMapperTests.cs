using FileCopier.Core;

namespace FileCopier.Tests;

public sealed class DestinationMapperTests
{
    [Fact]
    public void Drops_volume_root_and_keeps_relative_path()
    {
        var mapper = new DestinationMapper(@"C:\dest");

        Assert.True(mapper.TryMap(@"C:\Data\sub\a.txt", out var destination, out var error), error);
        Assert.Equal(@"C:\dest\Data\sub\a.txt", destination, ignoreCase: true);
    }

    [Fact]
    public void Different_drives_map_to_same_destination()
    {
        var mapper = new DestinationMapper(@"C:\dest");

        Assert.True(mapper.TryMap(@"C:\Data\a.txt", out var first, out _));
        Assert.True(mapper.TryMap(@"D:\Data\a.txt", out var second, out _));

        Assert.Equal(first, second, ignoreCase: true);
    }

    [Fact]
    public void Unc_source_drops_server_and_share()
    {
        var mapper = new DestinationMapper(@"C:\dest");

        Assert.True(mapper.TryMap(@"\\server\share\dir\f.txt", out var destination, out var error), error);
        Assert.Equal(@"C:\dest\dir\f.txt", destination, ignoreCase: true);
    }

    [Fact]
    public void Volume_root_maps_to_destination_root()
    {
        var mapper = new DestinationMapper(@"C:\dest");

        Assert.True(mapper.TryMap(@"C:\", out var destination, out var error), error);
        Assert.Equal(mapper.Root, destination, ignoreCase: true);
    }

    [Fact]
    public void Every_mapping_stays_under_root()
    {
        var mapper = new DestinationMapper(@"C:\dest");

        Assert.True(mapper.TryMap(@"C:\a\..\b\c.txt", out var destination, out var error), error);
        Assert.True(PathUtil.IsUnderOrEqual(destination, mapper.Root));
    }
}
