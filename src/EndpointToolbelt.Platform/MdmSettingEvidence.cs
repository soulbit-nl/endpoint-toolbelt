using System;
using System.Linq;

namespace EndpointToolbelt.Platform;

public static class MdmSettingEvidence
{
    /// <summary>
    /// CSP paths whose errors Windows writes on every enrolled device without a consequence, so
    /// they are not counted as failed settings (they stay in the support package, marked). The paths
    /// and their reasons:
    /// the ADMX ingestion receiver's "FakePolicy" (written by Windows itself, never assigned by an
    /// administrator), Windows Autopilot device preparation's page status (errors on a
    /// device that does not use device preparation), and the MDM client's certificate pinning
    /// rules (a DMClient node the service addresses on every device; not an assigned setting).
    /// </summary>
    private static readonly string[] KnownHarmlessPaths =
    {
        "/Policy/ConfigOperations/ADMXInstall/Receiver/Properties/Policy/FakePolicy/",
        "/DevicePreparation/PageStatus",
        "/CertPinning/PinRules",
    };

    public static bool KnownHarmless(string path)
        => path != null && KnownHarmlessPaths.Any(p => path.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0);
}
