using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace RazerBatteryTray;

/// <summary>
/// Outil de mise au point : génère une planche montrant l'icône pour plusieurs
/// niveaux, réduite à 16 px comme dans le tray puis agrandie sans lissage
/// pour juger la lisibilité pixel par pixel.
/// </summary>
public static class IconPreview
{
    public static void SaveContactSheet(string outputPath)
    {
        (int? Percent, bool Charging)[] samples =
        [
            (5, false), (21, false), (47, false), (76, false), (100, false),
            (21, true), (null, false),
        ];

        const int trayPx = 16;  // taille réelle dans la barre à 100 % d'échelle
        const int zoom = 8;
        const int cell = trayPx * zoom;
        const int gap = 12;

        using var sheet = new Bitmap(samples.Length * (cell + gap) + gap, cell + 2 * gap);
        using (var g = Graphics.FromImage(sheet))
        {
            // Fond sombre proche de la barre des tâches Windows 11.
            g.Clear(Color.FromArgb(32, 32, 32));
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            for (var i = 0; i < samples.Length; i++)
            {
                using var full = IconRenderer.RenderBitmap(samples[i].Percent, samples[i].Charging, 32);

                // Réduction à 16 px comme le fait Windows.
                using var small = new Bitmap(trayPx, trayPx);
                using (var gs = Graphics.FromImage(small))
                {
                    gs.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    gs.DrawImage(full, 0, 0, trayPx, trayPx);
                }

                var x = gap + i * (cell + gap);
                g.DrawImage(small, x, gap, cell, cell);
            }
        }

        sheet.Save(outputPath, ImageFormat.Png);
    }
}
