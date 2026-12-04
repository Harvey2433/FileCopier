using FileCopier.Core;

namespace FileCopier.Cli;

public sealed class AppOptions
{
    public string ListPath { get; init; } = Path.Combine(AppContext.BaseDirectory, "file.txt");

    /// <summary>是否通过 --list 显式指定；显式指定时不自动生成模板。</summary>
    public bool ListPathWasSpecified { get; init; }

    public string DestinationRoot { get; init; } = AppContext.BaseDirectory;

    public OverwritePolicy Overwrite { get; init; } = OverwritePolicy.Always;

    public bool DryRun { get; init; }

    public bool AssumeYes { get; init; }

    public bool Quiet { get; init; }

    public bool Verbose { get; init; }

    public bool NoColor { get; init; }

    public bool NoPause { get; init; }

    public bool Batch { get; init; }

    public bool Atomic { get; init; }

    public bool ShowHelp { get; init; }

    public bool ShowVersion { get; init; }

    public bool LogDisabled { get; init; }

    public string? LogPath { get; init; }

    /// <summary>文件数达到该值时要求确认，0 表示总是确认。</summary>
    public int ConfirmFileThreshold { get; init; } = 10_000;

    /// <summary>计划复制字节数达到该值时要求确认。</summary>
    public long ConfirmByteThreshold { get; init; } = 10L * 1024 * 1024 * 1024;
}
