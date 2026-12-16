using System.Text.Json;
using System.Text.Json.Serialization;

namespace NuGetAgeGate;

/// <summary>A reviewed decision to accept one version early. It stops working after <see cref="Expires"/>.</summary>
public sealed record EarlyApproval(string Package, string Version, string Reason, DateOnly Expires)
{
    public bool Covers(LockedPackage package) =>
        PackagePattern.IsMatch(Package, package.Id) &&
        Version.Equals(package.Version, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The contents of age-gate.json.</summary>
public sealed class GatePolicy
{
    public const string DefaultFileName = "age-gate.json";

    public int MinimumAgeDays { get; init; } = 7;
    public IReadOnlyList<string> InternalPackages { get; init; } = [];
    public IReadOnlyList<EarlyApproval> EarlyApprovals { get; init; } = [];

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // A typo such as "minimumAgeDay" must not silently fall back to the default.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static GatePolicy Load(string file)
    {
        try
        {
            var policy = JsonSerializer.Deserialize<GatePolicy>(File.ReadAllText(file), Json)
                ?? throw new GateException($"{file}: the policy is empty.");
            policy.Validate(file);
            return policy;
        }
        catch (JsonException e)
        {
            throw new GateException($"{file}: invalid policy near line {e.LineNumber + 1}. Check property names, values and commas.", e);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GateException($"{file}: cannot read the policy ({e.Message})", e);
        }
    }

    void Validate(string file)
    {
        if (MinimumAgeDays is < 1 or > 365)
            throw new GateException($"{file}: minimumAgeDays must be between 1 and 365.");

        foreach (var pattern in InternalPackages.Concat<string?>(EarlyApprovals.Select(a => a?.Package)))
            if (!PackagePattern.IsValid(pattern))
                throw new GateException($"{file}: '{pattern}' is not a valid pattern. Use an exact id or a prefix such as Contoso.*");

        foreach (var approval in EarlyApprovals)
            if (string.IsNullOrWhiteSpace(approval.Version) || string.IsNullOrWhiteSpace(approval.Reason))
                throw new GateException($"{file}: the approval for '{approval.Package}' needs an exact version and a reason.");
    }
}

/// <summary>Exact package ids, or a prefix that ends in ".*" (a bare "*" would switch the gate off).</summary>
public static class PackagePattern
{
    public static bool IsValid(string? pattern)
    {
        if (pattern is null) return false;
        var prefix = pattern.EndsWith(".*", StringComparison.Ordinal) ? pattern[..^2] : pattern;
        return prefix.Length > 0 && prefix.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');
    }

    public static bool IsMatch(string pattern, string id) =>
        pattern.EndsWith(".*", StringComparison.Ordinal)
            ? id.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : id.Equals(pattern, StringComparison.OrdinalIgnoreCase);
}
