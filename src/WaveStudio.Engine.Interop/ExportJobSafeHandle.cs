using Microsoft.Win32.SafeHandles;

namespace WaveStudio.Engine.Interop;

/// <summary>
/// Owns a native WsExportJobHandle. Per Spec Section 7.4, all ExportJobSafeHandle instances
/// MUST be disposed before disposing their parent EngineSafeHandle.
/// </summary>
public sealed class ExportJobSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public ExportJobSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal ExportJobSafeHandle(nint existingHandle)
        : base(ownsHandle: true)
    {
        SetHandle(existingHandle);
    }

    protected override bool ReleaseHandle()
    {
        NativeMethods.ExportDestroy(handle);
        return true;
    }
}
