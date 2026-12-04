using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FileCopier.Core;

/// <summary>大文件复制：CopyFileEx + 进度回调 + 取消；不可用时回退到 File.Copy。</summary>
internal static class NativeCopy
{
    private const int ProgressContinue = 0;
    private const int ProgressCancel = 1;

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int CopyProgressRoutine(
        long totalFileSize,
        long totalBytesTransferred,
        long streamSize,
        long streamBytesTransferred,
        uint streamNumber,
        uint callbackReason,
        IntPtr sourceFile,
        IntPtr destinationFile,
        IntPtr data);

#pragma warning disable SYSLIB1054 // 源生成器不适用于这个回调签名，保留 DllImport。
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileEx(
        string existingFileName,
        string newFileName,
        CopyProgressRoutine progressRoutine,
        IntPtr data,
        ref int cancel,
        uint copyFlags);
#pragma warning restore SYSLIB1054

    public static long CopyFileWithProgress(
        string source,
        string destination,
        Action<long>? onProgress,
        CancellationToken cancellationToken)
    {
        long transferred = 0;
        Exception? callbackFailure = null;
        var cancel = 0;

        CopyProgressRoutine callback = (
            totalFileSize,
            totalBytesTransferred,
            streamSize,
            streamBytesTransferred,
            streamNumber,
            callbackReason,
            sourceFile,
            destinationFile,
            data) =>
        {
            try
            {
                transferred = totalBytesTransferred;
                onProgress?.Invoke(totalBytesTransferred);

                return cancellationToken.IsCancellationRequested ? ProgressCancel : ProgressContinue;
            }
            catch (Exception ex)
            {
                callbackFailure = ex;
                return ProgressCancel;
            }
        };

        bool succeeded;
        try
        {
            succeeded = CopyFileEx(
                ToExtendedPath(source),
                ToExtendedPath(destination),
                callback,
                IntPtr.Zero,
                ref cancel,
                0);
        }
        catch (DllNotFoundException)
        {
            File.Copy(source, destination, overwrite: true);
            return new FileInfo(destination).Length;
        }
        catch (EntryPointNotFoundException)
        {
            File.Copy(source, destination, overwrite: true);
            return new FileInfo(destination).Length;
        }

        GC.KeepAlive(callback);

        if (callbackFailure is not null)
        {
            throw callbackFailure;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!succeeded)
        {
            var error = Marshal.GetLastWin32Error();
            var inner = new Win32Exception(error);
            throw new IOException($"CopyFileEx 失败（Win32 {error}）：{inner.Message}", inner);
        }

        return transferred > 0 ? transferred : new FileInfo(destination).Length;
    }

    private static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path;
        }

        if (path.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + path[2..];
        }

        return @"\\?\" + Path.GetFullPath(path);
    }
}
