using System.Text;
using AsyncAwaitAuditor.Contracts;

namespace AsyncAwaitAuditor.Infrastructure;

// Reports are the only thing this server writes: only inside one directory the user named at startup, only new .md/.json files, never through a link.
public sealed class ReportWriter(string? approvedDirectory)
{
    public ReportResult Write(ReportFormat format, string content, int findingCount, string outputPath)
    {
        var fullPath = Resolve(format, outputPath);
        RejectLinks(fullPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        RejectLinks(fullPath);
        using (var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write))
        {
            // A link swapped in between the checks and the open is caught here, and the file is removed rather than left outside the approved directory.
            if (TryFindLink(fullPath) is not null)
            {
                stream.Close();
                File.Delete(fullPath);
                throw new AuditException(ErrorCode.InvalidArgument, "The report path changed to a link while writing; nothing was kept.");
            }

            stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content));
        }

        return new ReportResult(fullPath, format, findingCount, new FileInfo(fullPath).Length);
    }

    private string Resolve(ReportFormat format, string outputPath)
    {
        if (approvedDirectory is null)
        {
            throw new AuditException(ErrorCode.InvalidArgument, "Report writing is disabled: start the server with --report-dir <directory> to approve an output location.");
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new AuditException(ErrorCode.InvalidArgument, "outputPath is required.");
        }

        var fullPath = Path.GetFullPath(outputPath, approvedDirectory);
        var expectedExtension = format == ReportFormat.Json ? ".json" : ".md";
        if (!Path.GetExtension(fullPath).Equals(expectedExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"A {format} report must be written to a {expectedExtension} file.");
        }

        if (!IsUnder(fullPath, approvedDirectory))
        {
            throw new AuditException(ErrorCode.InvalidArgument, $"outputPath must be inside the approved report directory '{approvedDirectory}'.");
        }

        return File.Exists(fullPath) ? throw new AuditException(ErrorCode.InvalidArgument, $"'{fullPath}' already exists; existing files are never overwritten.") : fullPath;
    }

    // A symlink or junction between the approved directory and the target would redirect the write outside it.
    private void RejectLinks(string fullPath) =>
        _ = TryFindLink(fullPath) is { } link ? throw new AuditException(ErrorCode.InvalidArgument, $"'{link}' is a symbolic link or junction; reports are not written through links.") : 0;

    private string? TryFindLink(string fullPath)
    {
        var approved = Path.GetFullPath(approvedDirectory!);
        for (FileSystemInfo? entry = File.Exists(fullPath) ? new FileInfo(fullPath) : new DirectoryInfo(Path.GetDirectoryName(fullPath)!); entry is not null && !SamePath(entry.FullName, approved) && IsUnder(entry.FullName, approved); entry = entry is FileInfo file ? file.Directory : (entry as DirectoryInfo)?.Parent)
        {
            if (entry.LinkTarget is not null)
            {
                return entry.FullName;
            }
        }

        return null;
    }

    private static bool SamePath(string left, string right) => Path.TrimEndingDirectorySeparator(left).Equals(Path.TrimEndingDirectorySeparator(right), StringComparison.OrdinalIgnoreCase);

    private static bool IsUnder(string path, string directory)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(directory), path);
        return relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
    }
}
