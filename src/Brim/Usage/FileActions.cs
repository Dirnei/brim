using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Brim.Usage;

/// <summary>What the user can do to a file or directory on the volume, outside the app's own picture of it.</summary>
internal static partial class FileActions
{
    /// <summary>Opens the system's file manager with the entry selected.</summary>
    /// <returns>Null, or why it did not work.</returns>
    public static string? ShowInFileManager(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Explorer takes the path as part of the switch, not as an argument of its own.
                Process.Start(new ProcessStartInfo("explorer.exe") { Arguments = $"/select,\"{path}\"" })?.Dispose();
            }
            else
            {
                var directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
                Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open", [directory]))?.Dispose();
            }

            return null;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            return exception.Message;
        }
    }

    public static bool CanMoveToRecycleBin => OperatingSystem.IsWindows();

    /// <summary>Moves a file or directory to the Recycle Bin, from where it can be restored.</summary>
    /// <returns>Null, or why it did not work.</returns>
    [SupportedOSPlatform("windows")]
    public static string? MoveToRecycleBin(string path)
    {
        if (!Exists(path))
        {
            return "It no longer exists.";
        }

        // The list of paths ends with two terminators; the marshaller adds the second.
        var from = Marshal.StringToHGlobalUni(path + "\0");
        try
        {
            var operation = new ShellFileOperation
            {
                Function = DeleteFunction,
                From = from,
                Flags = AllowUndo | NoConfirmation | Silent | WarnIfNotRecycled,
            };
            var result = SHFileOperation(ref operation);
            if (result != 0)
            {
                return $"Windows refused to move it to the Recycle Bin (code {result}).";
            }

            return operation.AnyOperationsAborted != 0 || Exists(path) ? "It was not moved to the Recycle Bin." : null;
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }

    /// <summary>Deletes a file, or a directory with everything in it, for good.</summary>
    /// <returns>Null, or why it did not work. After a failure, part of a directory may already be gone.</returns>
    public static string? DeletePermanently(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
            else
            {
                return "It no longer exists.";
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception.Message;
        }
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private const uint DeleteFunction = 3;
    private const ushort Silent = 0x0004;
    private const ushort NoConfirmation = 0x0010;
    private const ushort AllowUndo = 0x0040;

    /// <summary>Ask before deleting for good what is too large for the Recycle Bin, even with confirmations off.</summary>
    private const ushort WarnIfNotRecycled = 0x4000;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShellFileOperation
    {
        public nint Window;
        public uint Function;
        public nint From;
        public nint To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public nint NameMappings;
        public nint ProgressTitle;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    private static partial int SHFileOperation(ref ShellFileOperation operation);
}
