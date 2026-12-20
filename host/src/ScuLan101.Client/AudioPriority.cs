using System.Runtime.InteropServices;

namespace ScuLan101.Client;

/// <summary>Asks Windows to treat this program's audio work ahead of ordinary programs.</summary>
internal static partial class AudioPriority
{
    private const int ProcessPowerThrottling = 4;
    private const uint SlowerProcessor = 1;
    private const uint IgnoreTimerResolution = 4;

    /// <summary>Schedules the current thread as professional audio.</summary>
    public static void RaiseThread()
    {
        uint taskIndex = 0;
        _ = AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex);
    }

    /// <summary>Windows may slow down a program in the background, or on battery. This opts out.</summary>
    public static void PreventThrottling()
    {
        PowerThrottling never = new()
        {
            Version = 1,
            ControlMask = SlowerProcessor | IgnoreTimerResolution,
            StateMask = 0,
        };
        if (!SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref never, (uint)Marshal.SizeOf<PowerThrottling>()))
        {
            // Older versions of Windows don't know the second option.
            never.ControlMask = SlowerProcessor;
            _ = SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref never, (uint)Marshal.SizeOf<PowerThrottling>());
        }
    }

    private struct PowerThrottling
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [LibraryImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformation(nint process, int informationClass, ref PowerThrottling information, uint size);
}
