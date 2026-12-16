using System.Globalization;

namespace NuGetAgeGate;

public sealed record CommandLine(IReadOnlyList<string> Folders, string? PolicyFile, DateTimeOffset Now)
{
    public const string Usage = """
        Usage: nuget-age-gate [folder ...] [--policy <file>] [--as-of <date>]

          folder     Folders to scan for packages.lock.json. Default: the current folder.
          --policy   Policy file. Default: age-gate.json in the current folder, if there is one.
          --as-of    Pretend it is this UTC date (yyyy-MM-dd). For repeating an old check.

        Exit codes: 0 = passed, 1 = a package or project is blocked, 2 = the check could not run.
        """;

    public static CommandLine Parse(string[] args, TimeProvider clock)
    {
        var folders = new List<string>();
        string? policyFile = null;
        var now = clock.GetUtcNow();

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--policy":
                    policyFile = Value(args, ref i);
                    break;
                case "--as-of":
                    var text = Value(args, ref i);
                    if (!DateTimeOffset.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out now))
                        throw new GateException($"'{text}' is not a date. Use yyyy-MM-dd.");
                    if (now > clock.GetUtcNow())
                        throw new GateException("--as-of must not be in the future.");
                    break;
                case var option when option.StartsWith('-'):
                    throw new GateException($"Unknown option '{option}'. Run with --help to see the options.");
                default:
                    folders.Add(args[i]);
                    break;
            }
        }

        if (folders.Count == 0) folders.Add(".");
        foreach (var folder in folders)
            if (!Directory.Exists(folder))
                throw new GateException($"Folder not found: {folder}");

        if (policyFile is null && File.Exists(GatePolicy.DefaultFileName)) policyFile = GatePolicy.DefaultFileName;
        return new CommandLine(folders, policyFile, now);
    }

    static string Value(string[] args, ref int i) =>
        ++i < args.Length ? args[i] : throw new GateException($"{args[i - 1]} needs a value.");
}
