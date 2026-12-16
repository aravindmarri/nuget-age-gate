namespace NuGetAgeGate.Tests;

public sealed class GatePolicyTests : IDisposable
{
    readonly TempFolder folder = new();

    GatePolicy Load(string json) => GatePolicy.Load(folder.Write("age-gate.json", json));

    [Fact]
    public void Loads_a_complete_policy()
    {
        var policy = Load("""
            {
              "minimumAgeDays": 14,
              "internalPackages": ["Contoso.*"],
              "earlyApprovals": [
                { "package": "Some.Package", "version": "1.2.3", "reason": "Fixes our outage", "expires": "2026-12-31" }
              ]
            }
            """);

        Assert.Equal(14, policy.MinimumAgeDays);
        Assert.Equal("Contoso.*", Assert.Single(policy.InternalPackages));
        Assert.Equal(new DateOnly(2026, 12, 31), Assert.Single(policy.EarlyApprovals).Expires);
    }

    [Fact]
    public void Uses_seven_days_when_the_policy_does_not_say() => Assert.Equal(7, Load("{}").MinimumAgeDays);

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("""{ "minimumAgeDay": 14 }""")]
    [InlineData("""{ "minimumAgeDays": 0 }""")]
    [InlineData("""{ "internalPackages": ["*"] }""")]
    [InlineData("""{ "internalPackages": ["Contoso*"] }""")]
    [InlineData("""{ "internalPackages": [null] }""")]
    [InlineData("""{ "internalPackages": null }""")]
    [InlineData("""{ "earlyApprovals": [null] }""")]
    [InlineData("""{ "earlyApprovals": [{ "package": "X", "version": "1.0.0", "expires": "2026-12-31" }] }""")]
    [InlineData("""{ "earlyApprovals": [{ "package": "X", "version": "1.0.0", "reason": " ", "expires": "2026-12-31" }] }""")]
    [InlineData("""{ "earlyApprovals": [{ "package": "X", "version": "1.0.0", "reason": "No end date" }] }""")]
    public void Rejects_a_policy_that_is_wrong_or_too_wide(string json) =>
        Assert.Throws<GateException>(() => Load(json));

    [Theory]
    [InlineData("Contoso.*", "contoso.Core", true)]
    [InlineData("Contoso.*", "ContosoEvil", false)]
    [InlineData("Contoso.Core", "contoso.core", true)]
    [InlineData("Contoso.Core", "Contoso.Core.Extra", false)]
    public void Matches_package_patterns(string pattern, string id, bool expected) =>
        Assert.Equal(expected, PackagePattern.IsMatch(pattern, id));

    public void Dispose() => folder.Dispose();
}
