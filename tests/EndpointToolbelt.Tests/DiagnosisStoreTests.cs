using System;
using EndpointToolbelt.Service.State;
using Xunit;

namespace EndpointToolbelt.Tests;

public class DiagnosisStoreTests
{
    [Fact]
    public void ReuseAndExpiryUseTheOriginalStartTime()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var store = new DiagnosisStore("1.0.0", () => now);
        var first = store.Start("caller", "device", "device", true, out var created);
        Assert.True(created);
        now = now.AddMinutes(4);
        Assert.Same(first, store.Start("caller", "device", "device", true, out created));
        Assert.False(created);
        now = now.AddMinutes(1);
        Assert.NotSame(first, store.Start("caller", "device", "device", true, out created));
        Assert.True(created);
        now = now.AddMinutes(25);
        Assert.Equal(ResultCode.NoLongerAvailable, store.Find("caller", "device", first.Header.AnalysisId, out _));
    }

    [Fact]
    public void EndingAnAnalysisOnlyDisclosesItsExistenceToItsOwner()
    {
        var store = new DiagnosisStore("1.0.0", () => DateTime.UtcNow);
        var oldest = store.Start("caller", "scope-a", "deviceAndUser", false, out _);
        var second = store.Start("caller", "scope-a", "deviceAndUser", false, out _);
        store.Start("caller", "scope-a", "deviceAndUser", false, out _);
        Assert.Equal(ResultCode.NoLongerAvailable, store.Find("caller", "scope-a", oldest.Header.AnalysisId, out _));
        Assert.Equal(ResultCode.NotFound, store.Find("other", "scope-a", oldest.Header.AnalysisId, out _));
        Assert.Equal(ResultCode.Completed, store.Find("caller", "scope-a", second.Header.AnalysisId, out _));
        Assert.Equal(ResultCode.NoLongerAvailable, store.Find("caller", "scope-b", second.Header.AnalysisId, out _));
    }
}
