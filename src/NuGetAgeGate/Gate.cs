namespace NuGetAgeGate;

public enum Verdict
{
    OldEnough,
    Internal,
    ApprovedEarly,
    TooNew,
    ApprovalExpired,
    Unlisted,
    NotFound,
}

public sealed record PackageResult(LockedPackage Package, Verdict Verdict, DateTimeOffset? Published, string Detail)
{
    public bool Blocks => Verdict is Verdict.TooNew or Verdict.ApprovalExpired or Verdict.Unlisted or Verdict.NotFound;
}

/// <summary>Applies the policy to every locked package. It has no idea where the publish dates come from.</summary>
public sealed class Gate(GatePolicy policy, IPublishDateSource source, DateTimeOffset now)
{
    const int MaxParallelRequests = 8;

    public async Task<IReadOnlyList<PackageResult>> CheckAsync(IReadOnlyList<LockedPackage> packages, CancellationToken cancellation = default)
    {
        var results = new PackageResult[packages.Count];
        var options = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelRequests, CancellationToken = cancellation };

        await Parallel.ForAsync(0, packages.Count, options, async (i, token) =>
            results[i] = await CheckAsync(packages[i], token));

        return results;
    }

    async Task<PackageResult> CheckAsync(LockedPackage package, CancellationToken cancellation)
    {
        if (policy.InternalPackages.Any(pattern => PackagePattern.IsMatch(pattern, package.Id)))
            return new(package, Verdict.Internal, null, "internal, not checked");

        var info = await source.FindAsync(package.Id, package.Version, cancellation);

        var (verdict, detail) = info switch
        {
            null => (Verdict.NotFound, "not on nuget.org"),
            { Published: null } => (Verdict.Unlisted, "unlisted, publish date hidden"),
            { Published: { } published } when now - published >= TimeSpan.FromDays(policy.MinimumAgeDays)
                => (Verdict.OldEnough, ""),
            { Published: { } published }
                => (Verdict.TooNew, $"allowed from {published.AddDays(policy.MinimumAgeDays).UtcDateTime:yyyy-MM-dd HH:mm} UTC"),
        };

        if (verdict is Verdict.TooNew or Verdict.Unlisted)
            (verdict, detail) = ApplyApproval(package, verdict, detail);

        return new(package, verdict, info?.Published, detail);
    }

    (Verdict, string) ApplyApproval(LockedPackage package, Verdict verdict, string detail)
    {
        var approvals = policy.EarlyApprovals.Where(a => a.Covers(package)).ToList();
        if (approvals.Count == 0) return (verdict, detail);

        var latest = approvals.MaxBy(a => a.Expires)!;
        return latest.Expires >= DateOnly.FromDateTime(now.UtcDateTime)
            ? (Verdict.ApprovedEarly, $"until {latest.Expires:yyyy-MM-dd}: {latest.Reason}")
            : (Verdict.ApprovalExpired, $"approval expired {latest.Expires:yyyy-MM-dd}");
    }
}
