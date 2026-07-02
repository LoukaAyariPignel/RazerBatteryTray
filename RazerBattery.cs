using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RazerBatteryTray;

public record BatteryStatus(string Name, int Percent, bool Charging, string Source);

/// <summary>
/// Lit le niveau de batterie des périphériques Razer via le protocole HID
/// propriétaire (même protocole que le projet OpenRazer). Compatible avec
/// tout périphérique Razer exposant le canal de commande de 90 octets
/// (souris, claviers, casques sans fil...), en filaire, dongle ou dock,
/// avec ou sans Synapse.
///
/// Tout est en P/Invoke direct (pas de HidSharp) : le driver Razer refuse
/// l'ouverture en lecture/écriture, il faut un handle avec accès 0 — et le
/// P/Invoke pur est compatible NativeAOT.
/// </summary>
public static class RazerBattery
{
    private const int ReportLength = 91; // 1 octet report-id + 90 octets de trame Razer

    private const byte CommandClassPower = 0x07;
    private const byte CmdGetBatteryLevel = 0x80;
    private const byte CmdGetChargingState = 0x84;

    private const byte StatusBusy = 0x01;
    private const byte StatusSuccess = 0x02;

    private const byte StatusNotSupported = 0x05;

    // Le transaction id varie selon la gamme : 0x3F pour la plupart des
    // périphériques sans fil récents, 0x1F pour les filaires et gammes
    // classiques, 0x9F (Basilisk V3 Pro, dongles HyperPolling), 0x08
    // (certains BlackWidow sans fil), 0xFF et 0x80 (gammes anciennes).
    private static readonly byte[] TransactionIds = [0x3F, 0x1F, 0x9F, 0x08, 0xFF, 0x80];

    // Cache chemin d'interface -> transaction id qui fonctionne, pour ne pas
    // retester tous les ids à chaque cycle (économie d'USB et de CPU).
    private static readonly Dictionary<string, byte> TxIdCache = [];

    // Interfaces ayant répondu « commande non supportée » : périphériques
    // Razer sans batterie (clavier filaire...) — inutile de les réinterroger.
    private static readonly HashSet<string> NoBatteryCache = [];

    #region P/Invoke

    private const uint FileShareReadWrite = 0x1 | 0x2;
    private const uint OpenExisting = 3;
    private const int DIGCF_PRESENT = 0x02;
    private const int DIGCF_DEVICEINTERFACE = 0x10;
    private const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage, UsagePage;
        public ushort InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
        public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll")] private static extern bool HidD_SetFeature(SafeFileHandle device, byte[] buffer, uint length);
    [DllImport("hid.dll")] private static extern bool HidD_GetFeature(SafeFileHandle device, byte[] buffer, uint length);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsed);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr preparsed);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr preparsed, ref HIDP_CAPS caps);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetProductString(SafeFileHandle device, StringBuilder buffer, uint length);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)]
    private static extern bool HidD_GetSerialNumberString(SafeFileHandle device, StringBuilder buffer, uint length);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid classGuid, int index, ref SP_DEVICE_INTERFACE_DATA ifData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA ifData, IntPtr detail, int detailSize, out int required, IntPtr devInfoData);
    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    #endregion

    /// <summary>Lit la batterie de tous les périphériques Razer qui répondent.</summary>
    public static List<BatteryStatus> ReadAll()
    {
        var results = new List<BatteryStatus>();
        var seenDevices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in EnumerateCandidatePaths())
        {
            if (NoBatteryCache.Contains(path))
                continue;

            try
            {
                using var handle = OpenDevice(path);
                if (handle is null || handle.IsInvalid)
                    continue;

                if (!HasCommandChannel(handle))
                    continue;

                var level = QueryWithTxIdDiscovery(handle, path, CmdGetBatteryLevel);
                if (level is null)
                    continue;

                // Réponse 0 : périphérique endormi ou dongle sans périphérique
                // allumé — on ignore pour éviter d'afficher brièvement 0 %.
                if (level.Value == 0)
                    continue;

                var name = GetName(handle);

                // Un périphérique branché en filaire ET associé à son dongle
                // apparaît deux fois : dédup par numéro de série (deux
                // exemplaires du même modèle restent distincts), sinon par nom.
                var identity = GetSerial(handle) ?? name;
                if (!seenDevices.Add(identity))
                    continue;

                var charging = Query(handle, TxIdCache[path], CmdGetChargingState).Value ?? 0;
                var percent = (int)Math.Round(level.Value * 100.0 / 255.0);
                results.Add(new BatteryStatus(name, percent, charging != 0, "USB/Dongle"));
            }
            catch
            {
                // Périphérique occupé ou débranché entre-temps : on tente le suivant.
            }
        }

        results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return results;
    }

    /// <summary>Chemins des interfaces HID dont le matériel est Razer (VID 1532).</summary>
    private static List<string> EnumerateCandidatePaths()
    {
        var paths = new List<string>();
        HidD_GetHidGuid(out var hidGuid);
        var devInfo = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        try
        {
            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (var i = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, i, ref ifData); i++)
            {
                SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, IntPtr.Zero, 0, out var required, IntPtr.Zero);
                var detail = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // cbSize
                    if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, detail, required, out required, IntPtr.Zero))
                        continue;
                    var path = Marshal.PtrToStringUni(detail + 4);
                    if (path is not null && path.Contains("vid_1532", StringComparison.OrdinalIgnoreCase))
                        paths.Add(path);
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devInfo); }
        return paths;
    }

    /// <summary>Vrai si l'interface expose la trame de contrôle Razer de 90 octets.</summary>
    private static bool HasCommandChannel(SafeFileHandle handle)
    {
        if (!HidD_GetPreparsedData(handle, out var preparsed))
            return false;
        try
        {
            var caps = new HIDP_CAPS();
            return HidP_GetCaps(preparsed, ref caps) == HIDP_STATUS_SUCCESS
                   && caps.FeatureReportByteLength >= ReportLength;
        }
        finally { HidD_FreePreparsedData(preparsed); }
    }

    private static string GetName(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(127);
        if (HidD_GetProductString(handle, buffer, (uint)(buffer.Capacity * 2)))
        {
            var name = buffer.ToString().Replace("Razer ", "").Trim();
            if (name.Length > 0)
                return name;
        }
        return "Périphérique Razer";
    }

    private static string? GetSerial(SafeFileHandle handle)
    {
        var buffer = new StringBuilder(127);
        if (HidD_GetSerialNumberString(handle, buffer, (uint)(buffer.Capacity * 2)))
        {
            var serial = buffer.ToString().Trim();
            // Certains périphériques renvoient une chaîne vide ou factice.
            if (serial.Length > 3 && serial.Any(c => c != '0'))
                return serial;
        }
        return null;
    }

    private static SafeFileHandle? OpenDevice(string path)
    {
        // Accès 0 : suffisant pour HidD_Set/GetFeature, et accepté par le driver Razer.
        var handle = CreateFile(path, 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }
        return handle;
    }

    /// <summary>
    /// Interroge en réutilisant le transaction id mémorisé pour cette interface,
    /// sinon essaie chaque id connu et mémorise celui qui répond. Les interfaces
    /// qui répondent « non supporté » (pas de batterie) sont mises en cache
    /// négatif pour ne plus être réinterrogées.
    /// </summary>
    private static byte? QueryWithTxIdDiscovery(SafeFileHandle handle, string path, byte command)
    {
        if (TxIdCache.TryGetValue(path, out var cached))
        {
            var result = Query(handle, cached, command);
            if (result.Value is not null)
                return result.Value;
            TxIdCache.Remove(path); // le périphérique a peut-être changé de mode
        }

        foreach (var txId in TransactionIds)
        {
            var result = Query(handle, txId, command);
            if (result.Value is not null)
            {
                TxIdCache[path] = txId;
                return result.Value;
            }

            // Réponse structurée « commande non supportée » : ce périphérique
            // Razer n'a pas de batterie, inutile d'essayer les autres ids ni
            // de revenir aux prochains cycles.
            if (result.Status == StatusNotSupported)
            {
                NoBatteryCache.Add(path);
                return null;
            }
        }

        return null;
    }

    private readonly record struct QueryResult(byte? Value, byte Status);

    // Délais de relecture croissants : les récepteurs Razer répondent entre
    // 600 µs (souris standard) et 400 ms (récepteur Atheris, le plus lent
    // du catalogue d'après les délais définis dans les drivers OpenRazer).
    private static readonly int[] ReadDelaysMs = [60, 60, 130, 250];

    private static QueryResult Query(SafeFileHandle handle, byte transactionId, byte command)
    {
        var request = BuildRequest(transactionId, command);
        if (!HidD_SetFeature(handle, request, ReportLength))
            return new QueryResult(null, 0);

        byte status = 0;
        foreach (var delay in ReadDelaysMs)
        {
            Thread.Sleep(delay);

            var response = new byte[ReportLength];
            if (!HidD_GetFeature(handle, response, ReportLength))
                return new QueryResult(null, 0);

            status = response[1];

            // 0x00 : commande pas encore traitée (périphérique lent),
            // 0x01 : occupé — on relit après un délai plus long.
            if (status == 0x00 || status == StatusBusy)
                continue;

            // Vérifie que la réponse correspond bien à notre commande.
            var echoOk = response[7] == CommandClassPower && response[8] == command;
            if (status == StatusSuccess && echoOk)
                return new QueryResult(response[10], status); // arguments[1]

            return new QueryResult(null, echoOk ? status : (byte)0);
        }

        return new QueryResult(null, status);
    }

    private static byte[] BuildRequest(byte transactionId, byte command)
    {
        var buffer = new byte[ReportLength];
        buffer[0] = 0x00; // report id
        buffer[1] = 0x00; // status : nouvelle commande
        buffer[2] = transactionId;
        // [3..4] remaining packets = 0, [5] protocol type = 0
        buffer[6] = 0x02;              // data size
        buffer[7] = CommandClassPower; // command class
        buffer[8] = command;           // command id

        // CRC : XOR des octets de "remaining packets" à la fin des arguments.
        byte crc = 0;
        for (var i = 3; i < 89; i++)
            crc ^= buffer[i];
        buffer[89] = crc;

        return buffer;
    }

    /// <summary>Diagnostic : liste les interfaces Razer et le résultat brut de la requête.</summary>
    public static string DumpDevices()
    {
        var lines = new List<string>();
        foreach (var path in EnumerateCandidatePaths())
        {
            using var handle = OpenDevice(path);
            if (handle is null)
            {
                lines.Add($"path={path}\n  -> CreateFile a échoué");
                continue;
            }
            if (!HasCommandChannel(handle))
                continue;

            lines.Add($"nom={GetName(handle)} path={path}");
            var level = QueryWithTxIdDiscovery(handle, path, CmdGetBatteryLevel);
            lines.Add(level is null
                ? "  -> pas de réponse batterie (aucun transaction id ne fonctionne)"
                : $"  -> txid=0x{TxIdCache[path]:X2} niveau={level}/255");
        }
        return string.Join(Environment.NewLine, lines);
    }
}
