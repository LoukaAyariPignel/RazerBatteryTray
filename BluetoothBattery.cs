using System.Runtime.InteropServices;

namespace RazerBatteryTray;

/// <summary>
/// Repli quand le périphérique est connecté en Bluetooth : lecture de la
/// propriété « niveau de batterie » que Windows maintient pour les
/// périphériques Bluetooth LE (celle affichée dans Paramètres > Bluetooth).
/// P/Invoke pur (setupapi), compatible NativeAOT — pas de WinRT.
/// </summary>
public static class BluetoothBattery
{
    private const int DIGCF_PRESENT = 0x02;
    private const int DIGCF_ALLCLASSES = 0x04;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    // Nom convivial du périphérique.
    private static DEVPROPKEY DevpkeyName = new()
    {
        fmtid = new Guid("b725f130-47ef-101a-a5f1-02608c9eebac"),
        pid = 10,
    };

    // Niveau de batterie Bluetooth (octet 0-100) maintenu par Windows.
    private static DEVPROPKEY DevpkeyBluetoothBattery = new()
    {
        fmtid = new Guid("104ea319-6ee2-4701-bd47-8ddbf425bbe5"),
        pid = 2,
    };

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string enumerator, IntPtr hwndParent, int flags);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr devInfo, int index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDevicePropertyW(
        IntPtr devInfo, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key,
        out uint propertyType, byte[] buffer, uint bufferSize, out uint requiredSize, uint flags);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

    public static BatteryStatus? TryRead()
    {
        try
        {
            // Les périphériques Bluetooth LE sont énumérés sous « BTHLE ».
            var devInfo = SetupDiGetClassDevs(IntPtr.Zero, "BTHLE", IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (devInfo == new IntPtr(-1))
                return null;

            try
            {
                var data = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                for (var i = 0; SetupDiEnumDeviceInfo(devInfo, i, ref data); i++)
                {
                    var name = GetStringProperty(devInfo, ref data, ref DevpkeyName);
                    if (name is null || !IsRazerName(name))
                        continue;

                    var battery = GetByteProperty(devInfo, ref data, ref DevpkeyBluetoothBattery);
                    if (battery is >= 1 and <= 100)
                        return new BatteryStatus(name, battery.Value, false, "Bluetooth");
                }
            }
            finally { SetupDiDestroyDeviceInfoList(devInfo); }
        }
        catch
        {
            // Bluetooth indisponible : pas grave, on renvoie null.
        }

        return null;
    }

    // Familles de produits Razer : la plupart des périphériques BT s'annoncent
    // avec « Razer » ou l'un de ces noms de modèle.
    private static readonly string[] RazerNames =
    [
        "Razer", "DeathAdder", "Basilisk", "Naga", "Viper", "BlackWidow",
        "Orochi", "Kraken", "Barracuda", "Opus", "Hammerhead", "Huntsman",
        "Ornata", "Cynosa", "Tartarus", "Lancehead", "Mamba", "Atheris",
        "Pro Click", "ProClick", "Turret", "Kishi", "Seiren", "Nommo",
        "Leviathan", "BlackShark", "Nari", "Thresher", "Anzu", "Cobra",
        "HyperFlux", "Abyssus", "Diamondback", "Ouroboros", "Taipan",
    ];

    private static bool IsRazerName(string name)
    {
        foreach (var candidate in RazerNames)
            if (name.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static string? GetStringProperty(IntPtr devInfo, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key)
    {
        var buffer = new byte[512];
        if (!SetupDiGetDevicePropertyW(devInfo, ref data, ref key, out _, buffer, (uint)buffer.Length, out var size, 0))
            return null;
        return System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
    }

    private static byte? GetByteProperty(IntPtr devInfo, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key)
    {
        var buffer = new byte[4];
        if (!SetupDiGetDevicePropertyW(devInfo, ref data, ref key, out _, buffer, (uint)buffer.Length, out var size, 0) || size < 1)
            return null;
        return buffer[0];
    }
}
