using System.Text;
using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Roslyn;

// Reports are the only thing this server writes, so the destination is policed here: an approved directory when configured, never the analyzed source tree unless explicitly allowed.
public sealed class ReportWriter(string? approvedDirectory)
{
    public ReportResult Write(ReportFormat format, string content, int findingCount, string outputPath, string sourceRoot, bool allowInsideSourceTree, bool overwrite)
    {
        var fullPath = Resolve(format, outputPath, sourceRoot, allowInsideSourceTree);
        if (File.Exists(fullPath) && !overwrite)
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"'{fullPath}' already exists; pass overwrite=true to replace it.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return new ReportResult(fullPath, format, findingCount, new FileInfo(fullPath).Length);
    }

    private string Resolve(ReportFormat format, string outputPath, string sourceRoot, bool allowInsideSourceTree)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new AuditException(ErrorCode.InvalidArgument, "outputPath is required.");
        }

        if (approvedDirectory is null && !Path.IsPathRooted(outputPath))
        {
            throw new AuditException(ErrorCode.InvalidArgument, "outputPath must be absolute (or start the server with --report-dir to use relative paths).");
        }

        var fullPath = approvedDirectory is null ? Path.GetFullPath(outputPath) : Path.GetFullPath(outputPath, approvedDirectory);
        var expectedExtension = format == ReportFormat.Json ? ".json" : ".md";
        if (!Path.GetExtension(fullPath).Equals(expectedExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"A {format} report must be written to a {expectedExtension} file.");
        }

        if (approvedDirectory is not null)
        {
            return IsUnder(fullPath, approvedDirectory)
                ? fullPath
                : throw new AuditException(ErrorCode.InvalidArgument, $"outputPath must be inside the approved report directory '{approvedDirectory}'.");
        }

        return IsUnder(fullPath, sourceRoot) && !allowInsideSourceTree
            ? throw new AuditException(ErrorCode.InvalidArgument, "outputPath is inside the analyzed source tree; choose another directory, or pass allowInsideSourceTree=true only if the user asked for that location.")
            : fullPath;
    }

    private static bool IsUnder(string path, string directory)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(directory), path);
        return relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
}
