namespace NuGetAgeGate.Tests;

public sealed class ReportTests
{
    static readonly CommandLine Command = new(["."], "age-gate.json", new(2026, 12, 16, 0, 0, 0, TimeSpan.Zero));
    static readonly ScanResult Scan = new(["packages.lock.json"], [], []);

    static PackageResult Result(Verdict verdict, string detail) =>
        new(new LockedPackage("Some.Package", "1.2.3", false), verdict, Command.Now.AddDays(-2), detail);

    [Fact]
    public void Console_report_shows_the_policy_the_age_and_the_result()
    {
        var text = Report.ToConsole(Scan, [Result(Verdict.TooNew, "allowed from 2026-12-21")], new GatePolicy(), Command);

        Assert.Contains("Policy: age-gate.json", text);
        Assert.Contains("BLOCKED  2.0 days     Some.Package 1.2.3  transitive  allowed from 2026-12-21", text);
        Assert.Contains("FAILED: 1 problem(s) in 1 packages.", text);
    }

    [Fact]
    public void Text_from_the_policy_cannot_start_a_workflow_command()
    {
        var text = Report.ToConsole(Scan, [Result(Verdict.ApprovedEarly, "ok\n::error::injected")], new GatePolicy(), Command);

        Assert.DoesNotContain(text.Split('\n'), line => line.StartsWith("::"));
    }

    [Fact]
    public void Text_from_the_policy_cannot_break_the_summary_table()
    {
        var text = Report.ToMarkdown(Scan, [Result(Verdict.ApprovalExpired, "a | b\n<img src=x>")], new GatePolicy(), Command);

        Assert.Contains(@"a \| b \<img src=x\>", text);
    }
}
