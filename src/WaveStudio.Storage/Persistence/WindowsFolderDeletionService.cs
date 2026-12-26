using System.Runtime.InteropServices;
using WaveStudio.Core.Abstractions;
using WaveStudio.Core.Common;

namespace WaveStudio.Storage.Persistence;

public sealed class WindowsFolderDeletionService : IFolderDeletionService
{
    private const uint FoDelete = 0x0003;
    private const ushort FofSilent = 0x0004;
    private const ushort FofNoConfirmation = 0x0010;
    private const ushort FofAllowUndo = 0x0040;
    private const ushort FofNoErrorUi = 0x0400;

    public Result<bool> DeleteDirectory(string directoryPath, bool sendToRecycleBin)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return Result<bool>.Fail(ErrorCategory.UserRecoverable, "DELETE_PATH_EMPTY", "Directory path cannot be empty.");
        }

        string fullPath = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(fullPath))
        {
            return Result<bool>.Ok(false);
        }

        try
        {
            if (sendToRecycleBin && OperatingSystem.IsWindows())
            {
                var op = new ShFileOpStruct
                {
                    wFunc = FoDelete,
                    pFrom = fullPath + "\0\0",
                    pTo = null,
                    fFlags = (ushort)(FofAllowUndo | FofNoConfirmation | FofSilent | FofNoErrorUi)
                };

                int resultCode = SHFileOperationW(ref op);
                if (resultCode != 0 || op.fAnyOperationsAborted)
                {
                    return Result<bool>.Fail(
                        ErrorCategory.UserRecoverable,
                        "RECYCLE_BIN_DELETE_FAILED",
                        $"Windows Recycle Bin operation failed with code {resultCode}.");
                }

                return Result<bool>.Ok(true);
            }

            Directory.Delete(fullPath, recursive: true);
            return Result<bool>.Ok(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result<bool>.Fail(
                ErrorCategory.UserRecoverable,
                "FOLDER_DELETE_FAILED",
                $"Failed to delete directory '{fullPath}': {ex.Message}");
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public nint hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public nint hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShFileOpStruct fileOp);
}
