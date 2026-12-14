using AsyncAwaitAuditor.Contracts;
using AsyncAwaitAuditor.Application;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace AsyncAwaitAuditor.Tests.Roslyn;

internal static class TestCompilation
{
    private const string GlobalUsings = """
        global using System;
        global using System.Collections.Generic;
        global using System.IO;
        global using System.Linq;
        global using System.Net.Http;
        global using System.Threading;
        global using System.Threading.Tasks;
        global using Microsoft.AspNetCore.Builder;
        global using Microsoft.Extensions.DependencyInjection;
        global using Microsoft.Extensions.Hosting;
        global using Microsoft.Extensions.Logging;
        """;

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(LoadReferences);

    public static string FixturePath(string fileName) => Path.Combine(AppContext.BaseDirectory, "Fixtures", fileName);

    public static Task<IReadOnlyList<Finding>> DetectFixtureAsync(string fixtureFile, bool includeTestCode = false) =>
        AnalyzeFixtureAsync(AuditProfile.Blocking, fixtureFile, includeTestCode);

    public static Task<IReadOnlyList<Finding>> AnalyzeFixtureAsync(AuditProfile profile, string fixtureFile, bool includeTestCode = false) =>
        AnalyzeAsync(profile, File.ReadAllText(FixturePath(fixtureFile)), fixtureFile.Replace(".cs.txt", ".cs"), includeTestCode);

    public static Task<IReadOnlyList<Finding>> DetectAsync(string source, string path = "Test.cs", bool includeTestCode = false, params string[] extraReferenceAssemblies) =>
        AnalyzeAsync(AuditProfile.Blocking, source, path, includeTestCode, extraReferenceAssemblies);

    public static Task<IReadOnlyList<Finding>> AnalyzeAsync(AuditProfile profile, string source, string path = "Test.cs", bool includeTestCode = false, params string[] extraReferenceAssemblies) =>
        AuditEngine.AnalyzeAsync(Create(source, path, extraReferenceAssemblies), "", new[] { profile }, includeTestCode, CancellationToken.None);

    public static CSharpCompilation Create(string source, string path, params string[] extraReferenceAssemblies) => CSharpCompilation.Create(
        "TestAssembly",
        [CSharpSyntaxTree.ParseText(GlobalUsings, path: "GlobalUsings.cs"), CSharpSyntaxTree.ParseText(source, path: path)],
        References.Value.Concat(extraReferenceAssemblies.Select(name => (MetadataReference)new FakeAssemblyReference(name).Reference)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static IReadOnlyList<MetadataReference> LoadReferences()
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var aspNetDirectory = Path.Combine(runtimeDirectory, "..", "..", "Microsoft.AspNetCore.App", Path.GetFileName(runtimeDirectory));
        var directories = Directory.Exists(aspNetDirectory) ? new[] { runtimeDirectory, aspNetDirectory } : [runtimeDirectory];
        return directories
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.dll"))
            .Where(IsManagedAssembly)
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToList();
    }

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            System.Reflection.AssemblyName.GetAssemblyName(path);
            return true;
        } catch (BadImageFormatException)
        {
            return false;
        }
    }

    private sealed class FakeAssemblyReference(string assemblyName)
    {
        public MetadataReference Reference { get; } = CSharpCompilation
            .Create(assemblyName, [CSharpSyntaxTree.ParseText("namespace Marker { }")], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .ToMetadataReference();
    }
}
