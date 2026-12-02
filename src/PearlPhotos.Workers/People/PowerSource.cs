using System.Runtime.InteropServices;

namespace PearlPhotos.Workers;

/// <summary>
/// T205 (D60): whether this computer runs on its battery now (Windows' GetSystemPowerStatus). A computer without a battery,
/// or one Windows cannot tell about, is on mains power.
/// </summary>
public static class PowerSource
{
    public static bool IsOnBattery()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status))
            {
                return false;
            }

            // ACLineStatus: 0 offline (battery), 1 online, 255 unknown. BatteryFlag 128: no system battery.
            return status.ACLineStatus == 0 && status.BatteryFlag != 128;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}
