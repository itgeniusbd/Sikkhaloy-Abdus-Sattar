using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Sikkhaloy.SyncAgent;

/// <summary>Is there a network at all, and is the current internet connection metered (Windows Network List Manager).</summary>
internal static class NetworkCost
{
    private const uint CostFixed = 0x2;
    private const uint CostVariable = 0x4;
    private const uint OverDataLimit = 0x10000;
    private const uint Roaming = 0x40000;

    public static bool IsNetworkAvailable()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch
        {
            return true;
        }
    }

    /// <summary>True for a metered / roaming / over-limit connection; false when unknown.</summary>
    public static bool IsMetered()
    {
        object? manager = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"), throwOnError: false);
            if (type is null)
                return false;
            manager = Activator.CreateInstance(type);
            if (manager is not INetworkCostManager cost)
                return false;
            if (cost.GetCost(out var flags, IntPtr.Zero) != 0)
                return false;
            return (flags & (CostFixed | CostVariable | OverDataLimit | Roaming)) != 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (manager is not null && Marshal.IsComObject(manager))
                Marshal.ReleaseComObject(manager);
        }
    }

    [ComImport]
    [Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INetworkCostManager
    {
        [PreserveSig]
        int GetCost(out uint pCost, IntPtr pDestIPAddr);

        [PreserveSig]
        int GetDataPlanStatus(IntPtr pDataPlanStatus, IntPtr pDestIPAddr);

        [PreserveSig]
        int SetDestinationAddresses(uint length, IntPtr pDestIPAddrList, [MarshalAs(UnmanagedType.VariantBool)] bool bAppend);
    }
}
