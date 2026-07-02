using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace RazerBatteryTray;

/// <summary>
/// Dessine l'icône du tray : un badge arrondi dont la couleur de fond suit le
/// niveau (dégradé continu vert → rouge, teintes assombries pour le contraste)
/// avec le chiffre en blanc par-dessus. Le « % » est volontairement omis :
/// à 16 px réels il rendait le chiffre illisible ; l'info complète reste dans
/// le tooltip. Gris + « ? » si introuvable, liseré doré en bas si en charge.
/// </summary>
public static class IconRenderer
{
    private const int Size = 32;

    /// <summary>Rend l'icône et renvoie son HICON natif (à libérer par DestroyIcon).</summary>
    public static IntPtr Render(int? percent, bool charging)
    {
        using var bmp = RenderBitmap(percent, charging, Size);
        return bmp.GetHicon();
    }

    public static Bitmap RenderBitmap(int? percent, bool charging, int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.Transparent);

        var scale = size / 32f;
        var background = percent is int p ? ColorForLevel(p) : Color.FromArgb(105, 105, 105);
        var text = percent?.ToString() ?? "?";

        // Badge arrondi plein cadre.
        using (var path = RoundedRect(new RectangleF(0, 0, size - 1, size - 1), 7f * scale))
        using (var brush = new SolidBrush(background))
        {
            g.FillPath(brush, path);
        }

        // Liseré doré en bas pendant la charge, à l'intérieur du badge.
        if (charging)
        {
            using var chargePath = RoundedRect(new RectangleF(0, 0, size - 1, size - 1), 7f * scale);
            using var region = new Region(chargePath);
            g.Clip = region;
            using var chargeBrush = new SolidBrush(Color.Gold);
            g.FillRectangle(chargeBrush, 0, size - 5f * scale, size, 5f * scale);
            g.ResetClip();
        }

        // Chiffre blanc, le plus gros possible sans déborder.
        var area = new RectangleF(0, charging ? -1.5f * scale : 0, size - 1, size - 1);
        using var format = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip,
            Trimming = StringTrimming.None,
        };

        // Taille de police déterministe : on mesure à une taille de référence
        // puis on met à l'échelle pour occuper toute la largeur du badge
        // (MeasureString sous-estime parfois, d'où la marge de 4 %).
        float fontSize;
        using (var probe = new Font("Segoe UI", 100f, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            var m = g.MeasureString(text, probe, int.MaxValue, format);
            fontSize = 100f * Math.Min(size * 0.96f / m.Width, size * 1.05f / m.Height);
        }

        using (var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            g.DrawString(text, font, Brushes.White, area, format);
        }

        return bmp;
    }

    /// <summary>
    /// Dégradé continu rouge (0 %) → vert (100 %), avec des teintes assombries
    /// pour garder un bon contraste avec le chiffre blanc (le jaune vif du
    /// milieu de gamme rendrait le texte illisible).
    /// </summary>
    private static Color ColorForLevel(int percent)
    {
        var hue = 120.0 * Math.Clamp(percent, 0, 100) / 100.0; // 0° rouge → 120° vert

        // Autour du jaune (60°), on assombrit davantage.
        var distanceToYellow = Math.Abs(hue - 60.0) / 60.0; // 0 au jaune, 1 aux extrêmes
        var value = 0.55 + 0.17 * distanceToYellow;

        return FromHsv(hue, 0.95, value);
    }

    private static Color FromHsv(double hue, double saturation, double value)
    {
        var c = value * saturation;
        var x = c * (1 - Math.Abs(hue / 60.0 % 2 - 1));
        var m = value - c;
        var (r, g, b) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return Color.FromArgb(
            (int)Math.Round((r + m) * 255),
            (int)Math.Round((g + m) * 255),
            (int)Math.Round((b + m) * 255));
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
