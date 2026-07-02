# Lit le niveau de batterie et l'état de charge d'une Razer DeathAdder V2 Pro
# en parlant directement à la souris en USB (protocole HID Razer).
# Usage :  powershell -ExecutionPolicy Bypass -File .\Get-RazerBattery.ps1
#          ajouter -Raw pour voir les trames hexadécimales brutes
param([switch]$Raw)

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public static class RazerHid
{
    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, uint len);
    [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, uint len);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevs(ref Guid gClass, IntPtr enumerator, IntPtr hwndParent, int flags);
    [DllImport("setupapi.dll")]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid gClass, int index, ref SP_DEVICE_INTERFACE_DATA ifData);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA ifData, IntPtr detail, int detailSize, out int required, IntPtr devInfoData);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr template);

    // Trames brutes de la dernière interface interrogée avec succès.
    public static byte[] Req80, Resp80, Req84, Resp84;

    static byte[] BuildRequest(byte command)
    {
        var b = new byte[91];
        b[2] = 0x3F; // transaction id
        b[6] = 0x02; // data size
        b[7] = 0x07; // command class : alimentation
        b[8] = command;
        byte crc = 0;
        for (int i = 3; i < 89; i++) crc ^= b[i];
        b[89] = crc;
        return b;
    }

    static int Query(SafeFileHandle h, byte command)
    {
        var req = BuildRequest(command);
        if (!HidD_SetFeature(h, req, 91)) return -1;
        Thread.Sleep(80);
        var resp = new byte[91];
        if (!HidD_GetFeature(h, resp, 91)) return -1;

        if (command == 0x80) { Req80 = req; Resp80 = resp; }
        else { Req84 = req; Resp84 = resp; }

        if (resp[1] == 0x02 && resp[7] == 0x07 && resp[8] == command) return resp[10];
        return -1;
    }

    // Renvoie "niveau(0-255);charge(0/1);chemin" ou "" si introuvable.
    public static string Read()
    {
        Guid hidGuid; HidD_GetHidGuid(out hidGuid);
        const int DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
        IntPtr devInfo = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        try
        {
            var ifData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
            for (int i = 0; SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref hidGuid, i, ref ifData); i++)
            {
                int required;
                SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, IntPtr.Zero, 0, out required, IntPtr.Zero);
                IntPtr detail = Marshal.AllocHGlobal(required);
                try
                {
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6); // cbSize
                    if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref ifData, detail, required, out required, IntPtr.Zero))
                        continue;
                    string path = Marshal.PtrToStringUni(new IntPtr(detail.ToInt64() + 4));
                    string p = path.ToLowerInvariant();
                    if (!p.Contains("vid_1532")) continue;
                    if (!p.Contains("pid_007c") && !p.Contains("pid_007d")) continue;

                    using (var h = CreateFile(path, 0, 0x3, IntPtr.Zero, 3, 0, IntPtr.Zero))
                    {
                        if (h.IsInvalid) continue;
                        Req80 = Resp80 = Req84 = Resp84 = null; // ne garder que l'interface qui répond
                        int level = Query(h, 0x80);
                        if (level <= 0) continue; // mauvaise interface ou souris endormie
                        int charging = Query(h, 0x84);
                        return level + ";" + (charging == 1 ? 1 : 0) + ";" + path;
                    }
                }
                finally { Marshal.FreeHGlobal(detail); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(devInfo); }
        return "";
    }
}
'@

$result = [RazerHid]::Read()
if (-not $result) {
    Write-Host "Souris introuvable (éteinte, déconnectée ou en veille)" -ForegroundColor Red
    exit 1
}

$parts = $result.Split(';')
$level = [int]$parts[0]
$percent = [math]::Round($level * 100 / 255)
$isCharging = $parts[1] -eq '1'
$path = $parts[2]

if ($Raw) {
    # Couleurs partagées entre les octets du stream brut et les infos décodées.
    $cLevel  = 'Magenta'    # octet niveau batterie <-> pourcentage
    $cCharge = 'Yellow'     # octet état de charge  <-> ligne état de charge
    $cCmd    = 'Cyan'       # classe + commande
    $cStatus = 'Green'      # statut de la réponse (0x02 = succès)
    $cTxId   = 'Blue'       # transaction id
    $cCrc    = 'DarkYellow' # somme de contrôle

    function Write-Frame([byte[]]$bytes, [hashtable]$map) {
        for ($i = 0; $i -lt $bytes.Length; $i++) {
            if ($i % 16 -eq 0) { Write-Host -NoNewline "  " }
            $color = if ($map.ContainsKey($i)) { $map[$i] } else { 'DarkGray' }
            Write-Host -NoNewline ("{0:X2} " -f $bytes[$i]) -ForegroundColor $color
            if (($i + 1) % 16 -eq 0) { Write-Host "" }
        }
        if ($bytes.Length % 16 -ne 0) { Write-Host "" }
    }

    $reqMap    = @{ 2 = $cTxId; 7 = $cCmd; 8 = $cCmd; 89 = $cCrc }
    $resp80Map = @{ 1 = $cStatus; 2 = $cTxId; 7 = $cCmd; 8 = $cCmd; 10 = $cLevel;  89 = $cCrc }
    $resp84Map = @{ 1 = $cStatus; 2 = $cTxId; 7 = $cCmd; 8 = $cCmd; 10 = $cCharge; 89 = $cCrc }

    $connection = if ($path -match 'pid_007c') { "USB filaire" } else { "dongle HyperSpeed" }
    $chargeText = if ($isCharging) { "en charge" } else { "pas en charge" }

    $resp80 = [RazerHid]::Resp80
    $resp84 = [RazerHid]::Resp84
    $req80  = [RazerHid]::Req80
    $req84  = [RazerHid]::Req84

    Write-Host "Souris           : Razer DeathAdder V2 Pro"
    Write-Host "Connexion        : $connection"
    Write-Host "Interface HID    : $path"
    Write-Host -NoNewline "Statut réponse   : "
    Write-Host ("0x{0:X2} = succès" -f $resp80[1]) -ForegroundColor $cStatus
    Write-Host -NoNewline "Transaction id   : "
    Write-Host ("0x{0:X2}" -f $resp80[2]) -ForegroundColor $cTxId
    Write-Host -NoNewline "Classe+commande  : "
    Write-Host ("classe 0x{0:X2} (alimentation), commandes 0x{1:X2} (niveau) et 0x{2:X2} (charge)" -f $resp80[7], $resp80[8], $resp84[8]) -ForegroundColor $cCmd
    Write-Host -NoNewline "Niveau brut      : "
    Write-Host ("0x{0:X2} = {0}/255" -f $level) -ForegroundColor $cLevel
    Write-Host -NoNewline "Pourcentage      : "
    Write-Host "$percent %" -ForegroundColor $cLevel
    Write-Host -NoNewline "État de charge   : "
    Write-Host ("0x{0:X2} = {1}" -f $resp84[10], $chargeText) -ForegroundColor $cCharge
    Write-Host -NoNewline "CRC              : "
    Write-Host ("requêtes 0x{0:X2} / 0x{1:X2}, réponses 0x{2:X2} / 0x{3:X2}" -f $req80[89], $req84[89], $resp80[89], $resp84[89]) -ForegroundColor $cCrc
    Write-Host ""
    Write-Host "--- Trames brutes (91 octets : report id + trame Razer de 90) ---"
    Write-Host -NoNewline "Légende : "
    Write-Host -NoNewline "statut " -ForegroundColor $cStatus
    Write-Host -NoNewline "transaction-id " -ForegroundColor $cTxId
    Write-Host -NoNewline "classe+commande " -ForegroundColor $cCmd
    Write-Host -NoNewline "niveau " -ForegroundColor $cLevel
    Write-Host -NoNewline "charge " -ForegroundColor $cCharge
    Write-Host "crc" -ForegroundColor $cCrc
    Write-Host ""
    Write-Host "Requête 0x80 (niveau batterie) :"
    Write-Frame ([RazerHid]::Req80) $reqMap
    Write-Host "Réponse :"
    Write-Frame ([RazerHid]::Resp80) $resp80Map
    Write-Host ""
    Write-Host "Requête 0x84 (état de charge) :"
    Write-Frame ([RazerHid]::Req84) $reqMap
    Write-Host "Réponse :"
    Write-Frame ([RazerHid]::Resp84) $resp84Map
} else {
    $charging = if ($isCharging) { " (en charge)" } else { "" }
    Write-Host "DeathAdder V2 Pro : $percent %$charging" -ForegroundColor Green
}
