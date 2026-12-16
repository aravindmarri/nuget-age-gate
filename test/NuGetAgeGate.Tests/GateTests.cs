namespace NuGetAgeGate.Tests;

public sealed class GateTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    static readonly LockedPackage Package = new("Some.Package", "1.2.3", true);

    static async Task<PackageResult> CheckAsync(PublishInfo? info, GatePolicy? policy = null)
    {
        var gate = new Gate(policy ?? new GatePolicy(), new FakeSource(info), Now);
        return Assert.Single(await gate.CheckAsync([Package]));
    }

    static GatePolicy Approve(string version, DateOnly expires) =>
        new() { EarlyApprovals = [new EarlyApproval("Some.*", version, "Reviewed", expires)] };

    [Fact]
    public async Task Allows_a_version_that_is_exactly_old_enough()
    {
        var result = await CheckAsync(new(Now.AddDays(-7)));

        Assert.Equal(Verdict.OldEnough, result.Verdict);
        Assert.False(result.Blocks);
    }

    [Fact]
    public async Task Blocks_a_version_that_is_one_second_too_new_and_says_when_it_opens()
    {
        var result = await CheckAsync(new(Now.AddDays(-7).AddSeconds(1)));

        Assert.Equal(Verdict.TooNew, result.Verdict);
        Assert.True(result.Blocks);
        Assert.Contains("2026-12-16 12:00 UTC", result.Detail);
    }

    [Fact]
    public async Task Blocks_an_unlisted_version() =>
        Assert.True((await CheckAsync(new(Published: null))) is { Verdict: Verdict.Unlisted, Blocks: true });

    [Fact]
    public async Task Blocks_a_version_that_does_not_exist() =>
        Assert.True((await CheckAsync(null)) is { Verdict: Verdict.NotFound, Blocks: true });

    [Fact]
    public async Task An_early_approval_works_until_the_end_of_its_last_day()
    {
        var info = new PublishInfo(Now.AddDays(-1));

        Assert.Equal(Verdict.ApprovedEarly, (await CheckAsync(info, Approve("1.2.3", new(2026, 12, 16)))).Verdict);
        Assert.Equal(Verdict.ApprovalExpired, (await CheckAsync(info, Approve("1.2.3", new(2026, 12, 15)))).Verdict);
    }

    [Fact]
    public async Task An_early_approval_does_not_cover_the_next_version() =>
        Assert.Equal(Verdict.TooNew,
            (await CheckAsync(new(Now.AddDays(-1)), Approve("1.2.2", new(2026, 12, 31)))).Verdict);

    [Fact]
    public async Task An_early_approval_cannot_hide_a_missing_package() =>
        Assert.Equal(Verdict.NotFound, (await CheckAsync(null, Approve("1.2.3", new(2026, 12, 31)))).Verdict);

    [Fact]
    public async Task An_internal_package_is_never_sent_to_nuget_org()
    {
        var source = new FakeSource(null);
        var gate = new Gate(new GatePolicy { InternalPackages = ["Some.*"] }, source, Now);

        Assert.Equal(Verdict.Internal, Assert.Single(await gate.CheckAsync([Package])).Verdict);
        Assert.Equal(0, source.Calls);
    }

    sealed class FakeSource(PublishInfo? info) : IPublishDateSource
    {
        public int Calls { get; private set; }

        public Task<PublishInfo?> FindAsync(string id, string version, CancellationToken cancellation)
        {
            Calls++;
            return Task.FromResult(info);
        }
    }
}
