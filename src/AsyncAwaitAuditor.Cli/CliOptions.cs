namespace AsyncAwaitAuditor.Cli;

public sealed record CliOptions(string SolutionPath, IReadOnlyCollection<AuditProfile> Profiles, ReportFormat Format, string? OutputPath, bool IncludeTestCode)
{
    public const string Usage = """
        Usage: asyncawaitauditor audit <solution.sln|slnx> [--profile <name>]... [--format json|md] [--out <file>] [--include-tests]
          Profiles: Blocking, TaskConsumption, Cancellation, Lifetime, Io, Concurrency (default: all).
          Without --out the report goes to stdout. --out refuses to overwrite an existing file.
          Read-only, but loading runs the solution's MSBuild logic and analyzers: audit only solutions you trust.
        """;

    public static CliOptions Parse(string[] args)
    {
        if (args is not ["audit", var solution, .. var rest])
        {
            throw new ArgumentException("Expected: audit <solution>.");
        }

        var (profiles, format, output, includeTests) = (new List<AuditProfile>(), ReportFormat.Markdown, (string?)null, false);
        for (var index = 0; index < rest.Length; index++)
        {
            switch (rest[index])
            {
                case "--profile":
                    profiles.Add(ParseEnum<AuditProfile>(Value(rest, ref index), "profile"));
                    break;
                case "--format":
                    format = Value(rest, ref index).ToLowerInvariant() switch
                    {
                        "json" => ReportFormat.Json,
                        "md" or "markdown" => ReportFormat.Markdown,
                        var other => throw new ArgumentException($"Unknown format '{other}'. Valid: json, md."),
                    };
                    break;
                case "--out":
                    output = Value(rest, ref index);
                    break;
                case "--include-tests":
                    includeTests = true;
                    break;
                case var unknown:
                    throw new ArgumentException($"Unknown option '{unknown}'.");
            }
        }

        return new CliOptions(solution, profiles.Count == 0 ? Enum.GetValues<AuditProfile>() : profiles, format, output, includeTests);
    }

    private static string Value(string[] args, ref int index) =>
        ++index < args.Length ? args[index] : throw new ArgumentException($"{args[index - 1]} needs a value.");

    private static T ParseEnum<T>(string value, string name) where T : struct, Enum =>
        Enum.TryParse<T>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new ArgumentException($"Unknown {name} '{value}'. Valid: {string.Join(", ", Enum.GetNames<T>())}.");
}
