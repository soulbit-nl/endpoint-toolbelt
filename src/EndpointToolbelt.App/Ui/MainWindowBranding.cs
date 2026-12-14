using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using EndpointToolbelt.App.Core;
using EndpointToolbelt.Protocol;

namespace EndpointToolbelt.App.Ui;

/// <summary>
/// The organization's look in the window, as the service resolved it: its colours, its logo and name beside
/// the tabs, its own mascot (or none), its welcome on Home, its text on "My problem is not listed" and its
/// phone, mail and links beside the support contact. Without branding the window is the product's own.
/// The About dialog and the licence keep the product's credit whatever the branding.
/// </summary>
public partial class MainWindow
{
    private const int MaxLogoSide = 1024;
    private const int MaxMascotSide = 512;
    private static readonly Regex MailPattern = new(@"^[^@\s<>""(),;:\\\[\]]+@[^@\s<>""(),;:\\\[\]]+\.[^@\s<>""(),;:\\\[\]]+\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    private static readonly Regex PhonePattern = new(@"^[0-9 +\-()]{1,40}\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private BrandingInfo _branding;
    private string _brandingKey = "";

    /// <summary>The mascot is switched off by the organization's branding (mode none).</summary>
    private bool MascotSwitchedOff => _branding?.MascotMode == "none";

    /// <summary>Applies the branding of a status; nothing changes while it is the same as shown.</summary>
    private void ApplyBranding(BrandingInfo branding)
    {
        var key = BrandingKey(branding);
        if (key == _brandingKey) { return; }
        _brandingKey = key;
        _branding = branding;
        ThemeManager.SetBrandColors(Application.Current, branding?.PrimaryColor, branding?.AccentColor);

        var logo = BrandImages.Load(branding?.Logo, MaxLogoSide);
        BrandLogo.Source = logo;
        BrandLogo.Visibility = logo != null ? Visibility.Visible : Visibility.Collapsed;
        var name = branding?.DisplayName;
        BrandName.Text = name ?? "";
        BrandName.Visibility = string.IsNullOrEmpty(name) ? Visibility.Collapsed : Visibility.Visible;
        // The logo is decorative beside the name; with no name it carries the organization's name for a screen reader only when given.
        System.Windows.Automation.AutomationProperties.SetName(BrandLogo, string.IsNullOrEmpty(name) ? "" : name + " logo");
        BrandMark.Visibility = logo != null || !string.IsNullOrEmpty(name) ? Visibility.Visible : Visibility.Collapsed;

        BrandHomeIntro.Text = branding?.HomeIntro ?? "";
        BrandHomeIntro.Visibility = string.IsNullOrEmpty(branding?.HomeIntro) ? Visibility.Collapsed : Visibility.Visible;

        Mascot.SetCustomImages(CustomMascot(branding));
        ApplyHelpers();
        ShowSupportContact();
    }

    /// <summary>The custom mascot's images by mood, decoded here; null for the product's own (or when idle cannot be shown).</summary>
    private static IReadOnlyDictionary<HelperMood, ImageSource> CustomMascot(BrandingInfo branding)
    {
        if (branding?.MascotMode != "custom" || branding.MascotImages == null) { return null; }
        var moods = new Dictionary<HelperMood, ImageSource>();
        foreach (var image in branding.MascotImages)
        {
            if (!Enum.TryParse<HelperMood>(image.Mood, ignoreCase: true, out var mood) || !Enum.IsDefined(typeof(HelperMood), mood)) { continue; }
            var bitmap = BrandImages.Load(image, MaxMascotSide);
            if (bitmap != null) { moods[mood] = bitmap; }
        }
        return moods.ContainsKey(HelperMood.Idle) ? moods : null;
    }

    private static string BrandingKey(BrandingInfo b) => b == null ? "" : string.Join("\n", new[]
    {
        b.DisplayName, b.PrimaryColor, b.AccentColor, b.Logo?.Sha256, b.MascotMode, b.MascotName,
        string.Join(",", b.MascotImages?.Select(i => i.Mood + ":" + i.Sha256) ?? Enumerable.Empty<string>()),
        b.SupportPhone, b.SupportEmail, string.Join(",", b.SupportLinks?.Select(l => l.Label + "|" + l.Url) ?? Enumerable.Empty<string>()),
        b.HomeIntro, b.NotListedText,
    });

    /// <summary>The organization's phone, mail and other links as one line of text and links; empty when it set none.</summary>
    private void ShowBrandContact()
    {
        BrandContactBlock.Inlines.Clear();
        var parts = new List<Inline>();
        var phone = _branding?.SupportPhone;
        if (!string.IsNullOrEmpty(phone) && PhonePattern.IsMatch(phone)) { parts.Add(new Run("Phone " + phone)); }
        var mail = _branding?.SupportEmail;
        if (!string.IsNullOrEmpty(mail) && MailPattern.IsMatch(mail))
        {
            var link = new Hyperlink(new Run(mail));
            link.SetResourceReference(TextElement.ForegroundProperty, "LinkText");
            // Opened only on the user's click, and only as a mail address.
            link.Click += (_, _) => Open("mailto:" + mail);
            parts.Add(link);
        }
        foreach (var item in _branding?.SupportLinks ?? new List<BrandLinkInfo>())
        {
            var uri = Handover.SupportLink(item.Url);
            if (uri == null || string.IsNullOrWhiteSpace(item.Label)) { continue; }
            var link = new Hyperlink(new Run(item.Label)) { NavigateUri = uri, ToolTip = uri.Host };
            link.SetResourceReference(TextElement.ForegroundProperty, "LinkText");
            link.RequestNavigate += OnSupportLink;
            parts.Add(link);
        }
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0) { BrandContactBlock.Inlines.Add(new Run("  ·  ")); }
            BrandContactBlock.Inlines.Add(parts[i]);
        }
        BrandContactBlock.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void Open(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); } catch (Win32Exception) { }
    }

    /// <summary>The intro of "My problem is not listed", with the organization's own words after it when it set them.</summary>
    private string NotListedIntroText()
        => string.IsNullOrEmpty(_branding?.NotListedText) ? Handover.NotListedIntro : Handover.NotListedIntro + "\n\n" + _branding.NotListedText;
}
