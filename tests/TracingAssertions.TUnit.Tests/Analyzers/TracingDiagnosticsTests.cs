using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TracingAssertions.Analyzers;
using TracingAssertions.CodeFixes;

namespace TracingAssertions.TUnit.Tests.Analyzers;

/// <summary>Tests of the descriptors, their help links into the README, the code fixes' IDs, and the analyzers' shared
/// parts.</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class TracingDiagnosticsTests
{
    /// <summary>Every analyzer of the package.</summary>
    private static readonly DiagnosticAnalyzer[] Analyzers = [new ErrorStatusInTwoStepsAnalyzer(), new UnscopedCaptureAnalyzer()];

    /// <summary>The rules: ID, severity, enabled by default, category and a help link to the rule's README section.</summary>
    [Test]
    public async Task Descriptors_HaveTheDesignedSeverityAndHelpLink(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var descriptors = Analyzers.SelectMany(static a => a.SupportedDiagnostics).OrderBy(static d => d.Id, StringComparer.Ordinal).ToList();

        await Assert.That(descriptors.Select(static d => $"{d.Id} {d.DefaultSeverity} {d.IsEnabledByDefault} {d.Category} {d.HelpLinkUri}")).IsEquivalentTo(
        [
            "TRACEA001 Info True TracingAssertions https://tracingassertions.dev/#tracea001",
            "TRACEA002 Info True TracingAssertions https://tracingassertions.dev/#tracea002",
        ]);
    }

    /// <summary>Each code fix fixes the rule of its analyzer.</summary>
    [Test]
    public async Task CodeFixes_FixTheirRule(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using (Assert.Multiple())
        {
            await Assert.That(new ErrorStatusInTwoStepsCodeFixProvider().FixableDiagnosticIds).IsEquivalentTo(["TRACEA001"]);
            await Assert.That(new UnscopedCaptureCodeFixProvider().FixableDiagnosticIds).IsEquivalentTo(["TRACEA002"]);
        }
    }

    /// <summary>The README has a section heading for every rule, the anchor its help link points to, and the package README
    /// names every rule.</summary>
    [Test]
    public async Task Readmes_NameEveryRule(CancellationToken cancellationToken)
    {
        var root = RepositoryRoot();
        var readme = await File.ReadAllLinesAsync(Path.Combine(root, "README.md"), cancellationToken);
        var packageReadme = await File.ReadAllTextAsync(Path.Combine(root, "src", "TracingAssertions.TUnit", "README.md"), cancellationToken);
        var headings = readme.Where(static line => line.StartsWith("### TRACEA", StringComparison.Ordinal)).Select(static line => line[4..]).ToList();
        var ids = Analyzers.SelectMany(static a => a.SupportedDiagnostics).Select(static d => d.Id).ToList();

        using (Assert.Multiple())
        {
            await Assert.That(headings).IsEquivalentTo(ids);
            foreach (var id in ids)
            {
                await Assert.That(packageReadme).Contains(id, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>Each analyzer rejects a null context.</summary>
    [Test]
    public async Task Initialize_NullContext_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var analyzer in Analyzers)
        {
            await Assert.That(() => analyzer.Initialize(null!)).ThrowsExactly<ArgumentNullException>();
        }
    }

    /// <summary>A compilation without the libraries resolves no symbol and no member, and nothing throws.</summary>
    [Test]
    public async Task TracingSymbols_EmptyCompilation_ResolvesNothing(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var symbols = TracingSymbols.Create(CSharpCompilation.Create("Empty"));

        using (Assert.Multiple())
        {
            await Assert.That(symbols.Assert).IsNull();
            await Assert.That(symbols.SpanAssertions).IsNull();
            await Assert.That(symbols.SpanCaptureAssertions).IsNull();
            await Assert.That(symbols.SpanCapture).IsNull();
            await Assert.That(symbols.StatusDescription).IsNull();
            await Assert.That(symbols.SpanTreeRenderer).IsNull();
            await Assert.That(symbols.ActivitySamplingResult).IsNull();
            await Assert.That(symbols.BaseTestAttribute).IsNull();
            await Assert.That(symbols.NotInParallelAttribute).IsNull();
            await Assert.That(symbols.InheritsTestsAttribute).IsNull();
            await Assert.That(symbols.ArgumentsAttribute).IsNull();
            await Assert.That(symbols.DataSourceAttribute).IsNull();
            await Assert.That(symbols.HasNotInParallel(ImmutableArray<Microsoft.CodeAnalysis.AttributeData>.Empty)).IsFalse();
        }
    }

    /// <summary>A compilation with the libraries resolves the members the rules compare with.</summary>
    [Test]
    public async Task TracingSymbols_WithTheLibraries_ResolvesEverything(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var symbols = TracingSymbols.Create(AnalyzerHarness.Compile("class C { }"));

        using (Assert.Multiple())
        {
            await Assert.That(symbols.Assert?.ToDisplayString()).IsEqualTo("TUnit.Assertions.Assert");
            await Assert.That(symbols.SpanAssertions?.ContainingAssembly.Name).IsEqualTo("TracingAssertions.TUnit");
            await Assert.That(symbols.SpanCaptureAssertions?.ContainingAssembly.Name).IsEqualTo("TracingAssertions.TUnit");
            await Assert.That(symbols.SpanCapture?.ToDisplayString()).IsEqualTo("TracingAssertions.SpanCapture");
            await Assert.That(symbols.StatusDescription?.ToDisplayString()).IsEqualTo("System.Diagnostics.Activity.StatusDescription");
            await Assert.That(symbols.BaseTestAttribute?.ToDisplayString()).IsEqualTo("TUnit.Core.BaseTestAttribute");
            await Assert.That(symbols.SpanTreeRenderer?.ToDisplayString()).IsEqualTo("TracingAssertions.SpanTreeRenderer");
            await Assert.That(symbols.ActivitySamplingResult?.ToDisplayString()).IsEqualTo("System.Diagnostics.ActivitySamplingResult");
            await Assert.That(symbols.NotInParallelAttribute?.ToDisplayString()).IsEqualTo("TUnit.Core.NotInParallelAttribute");
            await Assert.That(symbols.InheritsTestsAttribute?.ToDisplayString()).IsEqualTo("TUnit.Core.InheritsTestsAttribute");
            await Assert.That(symbols.ArgumentsAttribute?.ToDisplayString()).IsEqualTo("TUnit.Core.ArgumentsAttribute");
            await Assert.That(symbols.DataSourceAttribute?.ToDisplayString()).IsEqualTo("TUnit.Core.IDataSourceAttribute");
        }
    }

    /// <summary>Finds the repository root: the folder of the solution file, above the test's output folder.</summary>
    /// <returns>The repository root.</returns>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory.GetFiles("TracingAssertions.TUnit.slnx").Length is 0)
        {
            directory = directory.Parent ?? throw new InvalidOperationException("No TracingAssertions.TUnit.slnx above " + AppContext.BaseDirectory);
        }

        return directory.FullName;
    }
}
