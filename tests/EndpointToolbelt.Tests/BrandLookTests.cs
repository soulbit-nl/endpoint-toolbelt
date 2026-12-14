using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.App.Ui;
using EndpointToolbelt.Protocol;
using Xunit;

namespace EndpointToolbelt.Tests;

public sealed class BrandLookTests
{
    private static void OnSta(Action action)
    {
        Exception error = null;
        var thread = new Thread(() =>
        {
            try { action(); } catch (Exception ex) { error = ex; }
            finally { System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) { throw new Xunit.Sdk.XunitException(error.ToString()); }
    }

    private static byte[] Png(int side)
    {
        var pixels = new byte[side * side * 4];
        var bitmap = BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    [Theory]
    [InlineData("#0B3D91", "#00A86B", false)]
    [InlineData("#0B3D91", "#00A86B", true)]
    [InlineData("#FFEB3B", "#FFF59D", false)]
    [InlineData("#FFEB3B", "#202020", true)]
    [InlineData("#777777", "#777777", false)]
    [InlineData("#000000", "#000000", true)]
    public void Brand_colours_are_derived_to_readable_button_and_link_colours(string primary, string accent, bool dark)
    {
        var derived = BrandColors.Derive(primary, accent, dark);
        Assert.True(BrandColors.Contrast(derived.ButtonText, derived.Button) >= BrandColors.MinContrast);
        Assert.True(BrandColors.Contrast(derived.ButtonText, derived.ButtonHover) >= BrandColors.MinContrast);
        foreach (var surface in BrandColors.Surfaces(dark))
        {
            Assert.True(BrandColors.Contrast(derived.Link, surface) >= BrandColors.MinContrast, primary + accent + dark);
        }
    }

    [Fact]
    public void A_colour_that_is_not_rrggbb_derives_nothing()
    {
        Assert.Null(BrandColors.Derive("blue", "#00A86B", false));
        Assert.Null(BrandColors.Derive("#0B3D91", null, false));
        Assert.Null(BrandColors.Derive("#0B3D9", "#00A86B", false));
    }

    [Fact]
    public void An_image_shows_only_when_its_bytes_still_have_the_hash_the_service_gave()
    {
        OnSta(() =>
        {
            var folder = Path.Combine(Path.GetTempPath(), "contoso-brand-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var bytes = Png(64);
                var path = Path.Combine(folder, "logo.png");
                File.WriteAllBytes(path, bytes);
                var sha = BrandImages.Sha256Hex(bytes);
                Assert.NotNull(BrandImages.Load(new BrandImageInfo { Path = path, Sha256 = sha }, 1024));
                Assert.Null(BrandImages.Load(new BrandImageInfo { Path = path, Sha256 = new string('0', 64) }, 1024));
                // Too large a side for its use, or not a PNG at all.
                Assert.Null(BrandImages.Decode(bytes, 32));
                Assert.Null(BrandImages.Decode(new byte[] { 1, 2, 3 }, 1024));
                Assert.Null(BrandImages.Load(new BrandImageInfo { Path = Path.Combine(folder, "missing.png"), Sha256 = sha.Replace('a', 'b') + "x" }, 1024));
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        });
    }

    [Fact]
    public void A_custom_mascot_shows_its_image_per_mood_and_idle_for_a_mood_it_lacks()
    {
        OnSta(() =>
        {
            var idle = BrandImages.Decode(Png(64), 512);
            var done = BrandImages.Decode(Png(96), 512);
            var mascot = new HelperCharacter();
            Assert.False(mascot.ShowsCustomImage);

            mascot.SetCustomImages(new Dictionary<HelperMood, ImageSource> { [HelperMood.Idle] = idle, [HelperMood.Done] = done });
            Assert.True(mascot.ShowsCustomImage);
            Assert.Same(idle, mascot.CustomImageShown);
            mascot.Mood = HelperMood.Done;
            Assert.Same(done, mascot.CustomImageShown);
            mascot.Mood = HelperMood.Error;
            Assert.Same(idle, mascot.CustomImageShown);

            // Without idle the product's own mascot stays.
            mascot.SetCustomImages(new Dictionary<HelperMood, ImageSource> { [HelperMood.Done] = done });
            Assert.False(mascot.ShowsCustomImage);
            mascot.SetCustomImages(null);
            Assert.False(mascot.ShowsCustomImage);
            Assert.Contains(mascot.PoseParts, p => p.Visibility == Visibility.Visible);
        });
    }
}
