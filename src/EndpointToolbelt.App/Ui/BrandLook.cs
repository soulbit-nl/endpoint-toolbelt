using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Ui;

/// <summary>
/// The colours the app uses for an organization's two brand colours. The colours are never used raw:
/// the button colour gets the text colour (white or near black) that reads at 4.5:1 on it, or is darkened
/// until white does; the link and focus colour is darkened (light theme) or lightened (dark theme) until it
/// reads at 4.5:1 on both the window and the card colour of the theme.
/// </summary>
public static class BrandColors
{
    public const double MinContrast = 4.5;
    private static readonly Color White = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color NearBlack = Color.FromRgb(0x1B, 0x1B, 0x1B);

    /// <summary>The theme's window and card colours, which a link must read on.</summary>
    public static IReadOnlyList<Color> Surfaces(bool dark) => dark
        ? new[] { Color.FromRgb(0x1A, 0x1A, 0x1A), Color.FromRgb(0x26, 0x26, 0x26) }
        : new[] { Color.FromRgb(0xF4, 0xF4, 0xF4), Color.FromRgb(0xFF, 0xFF, 0xFF) };

    public sealed class Derived
    {
        public Color Button { get; set; }
        public Color ButtonHover { get; set; }
        public Color ButtonText { get; set; }
        public Color Link { get; set; }
    }

    /// <summary>The derived colours; null when a colour is not #RRGGBB.</summary>
    public static Derived Derive(string primary, string accent, bool dark)
    {
        if (!TryParse(primary, out var button) || !TryParse(accent, out var link)) { return null; }
        var text = Contrast(White, button) >= MinContrast ? White : Contrast(NearBlack, button) >= MinContrast ? NearBlack : White;
        while (Contrast(text, button) < MinContrast) { button = Mix(button, Colors.Black, 0.05); }
        // The hover colour moves away from the surface a little, and keeps the text readable.
        var hover = Mix(button, dark ? White : Colors.Black, 0.15);
        if (Contrast(text, hover) < MinContrast) { hover = button; }
        var surfaces = Surfaces(dark);
        var toward = dark ? White : Colors.Black;
        for (var i = 0; i < 40 && surfaces.Any(s => Contrast(link, s) < MinContrast); i++) { link = Mix(link, toward, 0.05); }
        if (surfaces.Any(s => Contrast(link, s) < MinContrast)) { link = dark ? White : Colors.Black; }
        return new Derived { Button = button, ButtonHover = hover, ButtonText = text, Link = link };
    }

    public static bool TryParse(string hex, out Color color)
    {
        color = default;
        if (hex == null || hex.Length != 7 || hex[0] != '#') { return false; }
        if (!int.TryParse(hex.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)) { return false; }
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    /// <summary>The WCAG contrast ratio of two colours (1 to 21).</summary>
    public static double Contrast(Color a, Color b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);

    private static double Channel(byte value)
    {
        var v = value / 255.0;
        return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    private static Color Mix(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + (to.R - from.R) * amount),
        (byte)Math.Round(from.G + (to.G - from.G) * amount),
        (byte)Math.Round(from.B + (to.B - from.B) * amount));
}

/// <summary>
/// The organization's images (logo and mascot). The service checked where each file is and gave its
/// SHA-256; the app reads the file itself, shows it only when the bytes still have that hash, and decodes
/// it here, in the user's process, never in the service.
/// </summary>
public static class BrandImages
{
    public const int MaxBytes = 256 * 1024;
    private static readonly Dictionary<string, BitmapSource> Cache = new(StringComparer.Ordinal);

    /// <summary>The image, or null when it cannot be read, does not match its hash or is no PNG within the sizes.</summary>
    public static BitmapSource Load(BrandImageInfo image, int maxSide)
    {
        if (image == null || string.IsNullOrEmpty(image.Path) || string.IsNullOrEmpty(image.Sha256)) { return null; }
        if (Cache.TryGetValue(image.Sha256, out var cached)) { return cached; }
        var bytes = Read(image.Path);
        if (bytes == null || !string.Equals(Sha256Hex(bytes), image.Sha256, StringComparison.Ordinal)) { return null; }
        var bitmap = Decode(bytes, maxSide);
        if (bitmap != null) { Cache[image.Sha256] = bitmap; }
        return bitmap;
    }

    internal static BitmapSource Decode(byte[] bytes, int maxSide)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) { return null; }
            var frame = decoder.Frames[0];
            if (frame.PixelWidth < 1 || frame.PixelHeight < 1 || frame.PixelWidth > maxSide || frame.PixelHeight > maxSide) { return null; }
            frame.Freeze();
            return frame;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or OverflowException or IOException)
        {
            return null;
        }
    }

    private static byte[] Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) { return null; }
            var bytes = new byte[stream.Length];
            var read = 0;
            while (read < bytes.Length)
            {
                var n = stream.Read(bytes, read, bytes.Length - read);
                if (n == 0) { return null; }
                read += n;
            }
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    internal static string Sha256Hex(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }
}
