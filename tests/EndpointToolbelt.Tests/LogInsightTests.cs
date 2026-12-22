using System.Linq;
using EndpointToolbelt.App.Core;
using Xunit;

namespace EndpointToolbelt.Tests;

/// <summary>What the log viewer says about one line: codes, the IME's own wording, known noise, coverage and proof.</summary>
public class LogInsightTests
{
    [Fact]
    public void A_code_in_hex_or_as_a_negative_number_is_explained_from_the_shared_table()
    {
        var hex = LogInsight.Explain("[Win32App] app failed with 0x87D1041C");
        Assert.StartsWith("0x87D1041C (Installed, not detected): ", Assert.Single(hex));
        var negative = LogInsight.Explain("ErrorCode: -2016345060");
        Assert.StartsWith("0x87D1041C (Installed, not detected): ", Assert.Single(negative));
    }

    [Fact]
    public void An_Intune_code_without_a_public_meaning_is_named_as_such_and_never_guessed()
    {
        var note = Assert.Single(LogInsight.Explain("Uninstall failed, ErrorCode = 0x87D30017"));
        Assert.Equal("0x87D30017: an Intune code that Microsoft does not describe. Its meaning is not known; the lines before it show what happened.", note);
    }

    [Fact]
    public void A_sign_in_broker_code_is_named_as_one_and_points_to_the_Entra_code_on_the_line()
    {
        var note = Assert.Single(LogInsight.Explain("Sign-in error: Operation name: GetTokenSilently, Error: -895352823 (0xcaa20009), Description: AADSTS50011: The redirect URI does not match."));
        Assert.StartsWith("0xCAA20009: a code of the Windows sign-in broker (Web Account Manager).", note);
    }

    [Theory]
    [InlineData("[Win32App] Found native machine from WoW64 process: 34404", true)]
    [InlineData("LogonUser failed with error code : 1008", true)]
    [InlineData("[Proxy Poller] LogonUser failed with error code : 1008", true)]
    [InlineData("Not registering the new Channel URI as the previous channel is yet to expire", true)]
    [InlineData("[Flighting3] CheckEnabledFlights: ContosoFeature", true)]
    [InlineData("LogonUser failed with error code : 1326", false)]
    [InlineData("Detection failed. LogonUser failed with error code : 1008", false)]
    [InlineData("[Win32App] Found native machine from WoW64 process: 43620", false)]
    public void Known_noise_is_anchored_to_the_IMEs_own_wording(string line, bool noise)
        => Assert.Equal(noise, LogInsight.NoiseReason(line) != null);

    [Fact]
    public void The_IMEs_misleading_wording_is_explained()
    {
        Assert.Contains(LogInsight.Explain("\"Info\":{\"RemediationExitCode\":1,\"LastDetectExitCode\":1}"), n => n.Contains("not the remediation script's own"));
        Assert.Contains(LogInsight.Explain("[Win32App] got applicationDetectedByCurrentRule: False as system"), n => n.StartsWith("\"as system\" is fixed text"));
        Assert.Contains(LogInsight.Explain("[Win32App] SideCarScriptRequirementManager Launch powershell executor in user session"), n => n.Contains("signed-in user's session"));
        Assert.Contains(LogInsight.Explain("Powershell script is successfully executed. length of out=2, length of error=2"), n => n.StartsWith("The script wrote no output"));
        Assert.Contains(LogInsight.Explain("length of error=2"), n => n.StartsWith("The script wrote no error"));
        Assert.Empty(LogInsight.Explain("length of out=14, length of error=88"));
    }

    [Fact]
    public void App_ids_are_found_once_each_in_lowercase()
    {
        var ids = LogInsight.AppIds("app 11111111-2222-3333-4444-555555555555 and 11111111-2222-3333-4444-555555555555, AAAAAAAA-2222-3333-4444-555555555555");
        Assert.Equal(new[] { "11111111-2222-3333-4444-555555555555", "aaaaaaaa-2222-3333-4444-555555555555" }, ids.ToArray());
    }

    [Fact]
    public void Coverage_says_which_time_a_log_holds_and_when_it_is_cut_off()
    {
        Assert.Equal("AppWorkload.log: 120 entries, from 17:52:13 to 17:52:44.", LogInsight.Coverage("AppWorkload.log", "17:52:13", "17:52:44", 120, false));
        Assert.EndsWith("only its end is shown, so older entries are not in this view.", LogInsight.Coverage("AppWorkload.log", "17:52:13", "17:52:44", 1, true));
    }

    [Fact]
    public void Proof_keeps_the_lines_as_they_are_one_per_entry()
    {
        var proof = LogInsight.Proof("AgentExecutor.log", new[] { ("12:00:01", "Error", "AgentExecutor", "first\r\nsecond"), ("12:00:02", "Info", "", "CONTOSO-0042") });
        Assert.Equal("Proof from AgentExecutor.log:\r\n12:00:01  Error  AgentExecutor  first second\r\n12:00:02  Info  CONTOSO-0042\r\n", proof.Replace("\r\n", "\n").Replace("\n", "\r\n"));
    }

    [Theory]
    [InlineData("-2016345060", "0x87D1041C")]
    [InlineData("-2147024891", "0x80070005")]
    [InlineData("5", null)]
    public void A_negative_decimal_becomes_its_hex_code(string value, string hex)
        => Assert.Equal(hex, LogInsight.ToHex(value));
}
