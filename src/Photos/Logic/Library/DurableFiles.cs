using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Photos.Library;

/// <summary>
/// What .NET has no call for, so that a power cut does not undo a step that was said to be done: a folder is flushed after a file got its name in it, and the cache of a file that was just written is dropped before it is read back to be checked.
/// Linux only (the container); elsewhere both do nothing.
/// </summary>
public static class DurableFiles
{
    private const int ReadOnly = 0, DontNeed = 4, NotSupported = 95, Invalid = 22;

    public static void FlushFolder(string folder)
    {
        if (!OperatingSystem.IsLinux()) return;
        var fd = open(folder, ReadOnly);
        if (fd < 0) throw new IOException($"The folder cannot be opened to be flushed (error {Marshal.GetLastPInvokeError()}).");
        try
        {
            // some network drives cannot flush a folder; they say so and write through
            if (fsync(fd) != 0 && Marshal.GetLastPInvokeError() is not (Invalid or NotSupported)) throw new IOException($"The folder cannot be flushed (error {Marshal.GetLastPInvokeError()}).");
        }
        finally { _ = close(fd); }
    }

    public static void DropCache(SafeFileHandle handle)
    {
        if (OperatingSystem.IsLinux()) _ = posix_fadvise((int)handle.DangerousGetHandle(), 0, 0, DontNeed);       // only a hint: a failure changes nothing
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", SetLastError = true)]
    private static extern int fsync(int fd);

    [DllImport("libc", SetLastError = true)]
    private static extern int close(int fd);

    [DllImport("libc")]
    private static extern int posix_fadvise(int fd, long offset, long length, int advice);
}
