using Microsoft.Win32.SafeHandles;

namespace WaveStudio.Engine.Interop;

public sealed class EngineSafeHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public EngineSafeHandle()
        : base(ownsHandle: true)
    {
    }

    internal EngineSafeHandle(nint existingHandle)
        : base(ownsHandle: true)
    {
        SetHandle(existingHandle);
    }

    protected override bool ReleaseHandle()
    {
        NativeMethods.EngineDestroy(handle);
        return true;
    }
}
