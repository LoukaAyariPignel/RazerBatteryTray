namespace RazerBatteryTray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // Mode aperçu : génère une planche d'icônes telles qu'elles apparaissent
        // à 16 px dans le tray (agrandies x8 pour inspection) et quitte.
        if (args.Length > 1 && args[0] == "--render")
        {
            try { IconPreview.SaveContactSheet(args[1]); }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "render-error.txt"), ex.ToString());
            }
            return;
        }

        // Mode diagnostic : écrit le résultat de la lecture dans un fichier et quitte.
        if (args.Length > 0 && args[0] == "--probe")
        {
            var devices = RazerBattery.ReadAll();
            var result = devices.Count == 0
                ? "introuvable"
                : string.Join(Environment.NewLine,
                    devices.Select(d => $"{d.Name}: {d.Percent}% charging={d.Charging} source={d.Source}"));
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "probe.txt"),
                result + Environment.NewLine + RazerBattery.DumpDevices());
            return;
        }

        // Une seule instance à la fois.
        using var mutex = new Mutex(initiallyOwned: true, "RazerBatteryTray_SingleInstance", out var isNew);
        if (!isNew)
            return;

        // Au tout premier lancement, active le démarrage automatique.
        var firstRunMarker = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RazerBatteryTray", "firstrun");
        if (!File.Exists(firstRunMarker))
        {
            StartupManager.Enable();
            Directory.CreateDirectory(Path.GetDirectoryName(firstRunMarker)!);
            File.WriteAllText(firstRunMarker, "");
        }

        TrayApp.Run();
    }
}
