using System;
using System.Linq;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>
/// The device report's "Device registration" section: the device key's facts always, the last
/// failed sign-in token attempt only without a token, one sentence each, and never a value that
/// can name a user, a tenant or an endpoint.
/// </summary>
public sealed class DeviceRegistrationTests
{
    private static readonly string[] Healthy =
    {
        "+----------------------------------------------------------------------+",
        "| Device Details                                                       |",
        "+----------------------------------------------------------------------+",
        "                     DeviceId : 00000000-0000-0000-0000-000000000001",
        "                  KeyProvider : Microsoft Platform Crypto Provider",
        "                 TpmProtected : YES",
        "             DeviceAuthStatus : SUCCESS",
        "| SSO State                                                            |",
        "                   AzureAdPrt : YES",
        "| Diagnostic Data                                                      |",
        "           AadRecoveryEnabled : NO",
        "                  KeySignTest : PASSED",
    };

    private static readonly string[] NoToken =
    {
        "                 TpmProtected : NO",
        "                  KeyProvider : Microsoft Software Key Storage Provider",
        "             DeviceAuthStatus : FAILED. Device is either disabled or deleted",
        "                   AzureAdPrt : NO",
        "           AadRecoveryEnabled : YES",
        "                  KeySignTest : MUST Run elevated to test.",
        "         Previous Prt Attempt : 2026-12-10 08:00:00.000 UTC",
        "               Attempt Status : 0xC000006D",
        "                User Identity : someone@contoso.example",
        "              Credential Type : Password",
        "               Correlation ID : 00000000-0000-0000-0000-000000000002",
        "                 Endpoint URI : https://login.microsoftonline.com/contoso.example/oauth2/token/",
        "                  HTTP Method : POST",
        "                   HTTP Error : 0x0",
        "                  HTTP status : 400",
        "            Server Error Code : invalid_grant",
        "     Server Error Description : AADSTS50126: Error validating credentials due to invalid username or password for someone@contoso.example.",
    };

    [Fact]
    public void A_healthy_device_shows_its_key_facts_each_with_what_it_means_and_no_token_attempt()
    {
        var lines = DeviceRegistration.Lines(DsregInfo.Parse(Healthy));

        Assert.Equal(new[] { "Device auth", "TPM key", "Key provider", "Key sign test", "Key recovery" }, lines.Select(l => HtmlReport.Pair(l).Label));
        Assert.Contains(lines, l => l.EndsWith(": SUCCESS. The device proved itself to Microsoft Entra ID with its device key.", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("PASSED. A test signature with the device key worked."));
        Assert.DoesNotContain(lines, l => l.StartsWith("Token", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_sign_in_token_the_last_attempt_is_explained_from_its_codes_only()
    {
        var dsreg = DsregInfo.Parse(NoToken);
        var lines = DeviceRegistration.Lines(dsreg);
        var text = string.Join("\n", lines);

        Assert.Contains("FAILED. The device could not prove itself", text);
        Assert.Contains("NO. The device key is a software key", text);
        Assert.Contains("YES. The device's keys cannot be used and are marked for recovery", text);
        Assert.Contains("not tested. dsregcmd tests the device key only when it runs as an administrator.", text);
        Assert.Contains("0xc000006d. The status of the last attempt", text);
        Assert.Contains("Password. The credential the last attempt used", text);
        Assert.Contains("HTTP error 0x0, status 400. Microsoft Entra ID received the request and refused it", text);
        Assert.Contains("invalid_grant (AADSTS50126). Microsoft Entra ID's reason", text);

        // Nothing that names the user, the tenant or the endpoint; of the description only its code.
        Assert.Equal("AADSTS50126", dsreg.PrtAadsts);
        Assert.DoesNotContain("contoso", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("someone", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("00000000-0000-0000-0000-000000000002", text);
        Assert.DoesNotContain("invalid username", text);
    }

    [Fact]
    public void A_device_auth_test_that_could_not_run_is_not_read_as_a_disabled_or_deleted_device()
    {
        var text = DeviceRegistration.DeviceAuth("FAILED. ERROR");
        Assert.StartsWith("not tested. dsregcmd could not run the test", text);
        Assert.DoesNotContain("deleted", text);
        Assert.Contains("disabled or deleted", DeviceRegistration.DeviceAuth("FAILED. Device is either disabled or deleted"));
    }

    [Fact]
    public void Of_several_token_attempts_the_newest_is_shown_with_its_own_fields_only()
    {
        var dsreg = DsregInfo.Parse(new[]
        {
            "AzureAdPrt : NO",
            "AcquirePrtDiagnostics : PRESENT",
            "Previous Prt Attempt : 2026-12-10 10:00:00.000 UTC",
            "Attempt Status : 0xc000006d",
            "HTTP Error : 0x80072efd",
            "RefreshPrtDiagnostics : PRESENT",
            "Previous Prt Attempt : 2026-12-10 11:00:00.000 UTC",
            "Attempt Status : 0xc0048512",
            "HTTP status : 400",
            "Server Error Code : invalid_grant",
        });

        Assert.Equal(new DateTime(2026, 12, 10, 11, 0, 0, DateTimeKind.Utc), dsreg.PrtAttemptUtc);
        Assert.Equal("0xc0048512", dsreg.PrtAttemptStatus);
        // The older attempt's transport error is not mixed into the newer one.
        Assert.Equal("", dsreg.PrtHttpError);
        Assert.Equal("invalid_grant", dsreg.PrtServerErrorCode);

        var older = DsregInfo.Parse(new[]
        {
            "AzureAdPrt : NO",
            "RefreshPrtDiagnostics : PRESENT",
            "Previous Prt Attempt : 2026-12-09 08:00:00.000 UTC",
            "Attempt Status : 0x1",
            "AcquirePrtDiagnostics : PRESENT",
            "Previous Prt Attempt : 2026-12-10 08:00:00.000 UTC",
            "Attempt Status : 0x2",
        });
        Assert.Equal("0x2", older.PrtAttemptStatus);
    }

    [Fact]
    public void An_on_premises_token_attempt_on_a_hybrid_device_is_never_taken_for_the_entra_one()
    {
        var dsreg = DsregInfo.Parse(new[]
        {
            "| SSO State                                                            |",
            "                   AzureAdPrt : NO",
            "        AcquirePrtDiagnostics : PRESENT",
            "         Previous Prt Attempt : 2026-12-10 10:00:00.000 UTC",
            "               Attempt Status : 0xc000006d",
            "                EnterprisePrt : NO",
            "        AcquirePrtDiagnostics : PRESENT",
            "         Previous Prt Attempt : 2026-12-10 11:00:00.000 UTC",
            "               Attempt Status : 0xc0000001",
            "            Server Error Code : enterprise_error",
            "| Diagnostic Data                                                      |",
            "               Attempt Status : 0xc0000002",
        });

        Assert.Equal("0xc000006d", dsreg.PrtAttemptStatus);
        Assert.Equal(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc), dsreg.PrtAttemptUtc);
        Assert.Equal("", dsreg.PrtServerErrorCode);
    }

    [Theory]
    [InlineData("0x80072efd", "200", "The request did not get through")]
    [InlineData("0x0", "200", "The request reached Microsoft Entra ID.")]
    [InlineData("", "401", "received the request and refused it")]
    public void The_network_line_tells_a_blocked_request_from_a_refused_one(string error, string status, string expected)
        => Assert.Contains(expected, DeviceRegistration.Network(error, status));

    [Fact]
    public void A_value_in_an_unexpected_form_is_not_shown()
    {
        Assert.Equal("another kind. The credential the last attempt used (a password, or NGC for Windows Hello for Business).", DeviceRegistration.Credential("someone@contoso.example"));
        Assert.StartsWith("another error.", DeviceRegistration.Answer("see https://contoso.example", ""));
        Assert.StartsWith("shown in a form this report does not show.", DeviceRegistration.Attempt("call someone@contoso.example"));
        Assert.Null(DeviceRegistration.Network("not a code", "four hundred"));
        Assert.Equal("", DeviceRegistration.AadstsCode("no code here"));
        Assert.Empty(DeviceRegistration.Lines(DsregInfo.Parse(new[] { "AzureAdJoined : YES" })));
        Assert.Empty(DeviceRegistration.Lines(null));
    }

    [Fact]
    public void The_text_report_and_the_html_export_have_the_section()
    {
        var dsreg = DsregInfo.Parse(NoToken);
        var facts = new DeviceFacts { ComputerName = "PC-CONTOSO-01", User = "CONTOSO\\user" };
        var generated = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

        var text = DeviceReport.Build(facts, dsreg, Array.Empty<HealthResult>(), Array.Empty<string>(), generated, "1.2.2", zone: TimeZoneInfo.Utc);
        Assert.Contains("----- DEVICE REGISTRATION -----", text);
        Assert.Contains("Token answer     : invalid_grant (AADSTS50126)", text);

        var html = HtmlReport.Build(facts, dsreg, Array.Empty<HealthResult>(), Array.Empty<string>(), generated, "1.2.2", zone: TimeZoneInfo.Utc);
        Assert.Contains("<h2 id=\"registration\" style=\"margin-top:28px\">Device registration</h2>", html);
        Assert.Contains("<th>Token answer</th>", html);

        var none = DeviceReport.Build(facts, DsregInfo.Parse(Array.Empty<string>()), Array.Empty<HealthResult>(), Array.Empty<string>(), generated, "1.2.2", zone: TimeZoneInfo.Utc);
        Assert.Contains("(dsregcmd did not show these facts)", none);
    }
}
