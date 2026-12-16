using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace TracingAssertions.TUnit.Tests.Analyzers;

/// <summary>
/// Compiles C# snippets against the assemblies this test runs with (the BCL, TUnit and TracingAssertions) and runs an
/// analyzer on them, or applies a code fix in a workspace. A snippet marks each expected diagnostic as
/// <c>{|TRACEA001:code|}</c>; markers may nest. A snippet must compile without errors, so a test cannot pass on code a
/// consumer could not write.
/// </summary>
internal static class AnalyzerHarness
{
    /// <summary>The using directives every snippet starts with.</summary>
    internal const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Diagnostics;
        using System.Threading;
        using System.Threading.Tasks;
        using TracingAssertions;
        using TUnit.Assertions;
        using TUnit.Assertions.Extensions;
        using TUnit.Core;

        """;

    /// <summary>The paths of the assemblies the test runs with, the test assembly itself left out.</summary>
    private static readonly string[] PlatformPaths =
        [.. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(static path => !string.Equals(Path.GetFileName(path), "TracingAssertions.TUnit.Tests.dll", StringComparison.OrdinalIgnoreCase))];

    /// <summary>The metadata of <see cref="PlatformPaths"/>, created once.</summary>
    private static readonly Lazy<MetadataReference[]> Platform =
        new(static () => [.. PlatformPaths.Select(static path => MetadataReference.CreateFromFile(path))]);

    /// <summary>The options every snippet compiles with.</summary>
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);

    /// <summary>
    /// Runs <paramref name="analyzer"/> on the marked snippets and checks that it reports exactly the marked diagnostics,
    /// each with its descriptor's default severity.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="sources">The marked sources, one file each.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>A task that completes when the check passed.</returns>
    internal static Task VerifyAsync(DiagnosticAnalyzer analyzer, IReadOnlyList<string> sources, CancellationToken cancellationToken)
        => VerifyAsync(analyzer, sources, static _ => true, cancellationToken);

    /// <summary>
    /// Runs <paramref name="analyzer"/> on the marked snippets compiled against the assemblies that
    /// <paramref name="reference"/> keeps, and checks that it reports exactly the marked diagnostics.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="sources">The marked sources, one file each.</param>
    /// <param name="reference">Selects the assemblies to reference, by file name.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>A task that completes when the check passed.</returns>
    internal static async Task VerifyAsync(
        DiagnosticAnalyzer analyzer,
        IReadOnlyList<string> sources,
        Func<string, bool> reference,
        CancellationToken cancellationToken)
    {
        var expected = new List<string>();
        var trees = new List<SyntaxTree>();
        for (var i = 0; i < sources.Count; i++)
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"/0/Test{i}.cs");
            var (text, marks) = ParseMarkup(sources[i]);
            trees.Add(CSharpSyntaxTree.ParseText(text, ParseOptions, path, cancellationToken: cancellationToken));
            expected.AddRange(marks.Select(mark => Describe(mark.Id, Severity(analyzer, mark.Id), path, mark.Span)));
        }

        var compilation = CSharpCompilation.Create("Snippet", trees, References(reference), CompilationOptions());
        ThrowOnErrors(compilation, cancellationToken);
        var diagnostics = await compilation.WithAnalyzers([analyzer]).GetAnalyzerDiagnosticsAsync(cancellationToken);

        var actual = diagnostics
            .Select(static d => Describe(d.Id, d.Severity, d.Location.SourceTree!.FilePath, d.Location.SourceSpan))
            .Order(StringComparer.Ordinal)
            .ToList();
        expected.Sort(StringComparer.Ordinal);

        if (!actual.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "The diagnostics differ.\nExpected:\n" + string.Join('\n', expected) + "\nActual:\n" + string.Join('\n', actual)
                + "\nMessages:\n" + string.Join('\n', diagnostics.Select(static d => d.ToString())));
        }
    }

    /// <summary>Runs <paramref name="analyzer"/> on one snippet and returns its diagnostics, for checks of the message
    /// and the locations.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="source">The source, without markup.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The diagnostics, in source order.</returns>
    internal static async Task<ImmutableArray<Diagnostic>> DiagnosticsAsync(DiagnosticAnalyzer analyzer, string source, CancellationToken cancellationToken)
    {
        var compilation = Compile(source);
        ThrowOnErrors(compilation, cancellationToken);
        var diagnostics = await compilation.WithAnalyzers([analyzer]).GetAnalyzerDiagnosticsAsync(cancellationToken);
        return [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start)];
    }

    /// <summary>
    /// Runs <paramref name="analyzer"/> on <paramref name="source"/>, which need not compile (the code of a test while it
    /// is being written), and returns the compiler's errors, the analyzer's diagnostics, and the exceptions the analyzer
    /// threw.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="source">The source, without markup.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The compiler's error IDs, the IDs of the analyzer's diagnostics, and the analyzer's exceptions.</returns>
    internal static async Task<(IReadOnlyList<string> Errors, IReadOnlyList<string> Diagnostics, IReadOnlyList<Exception> Exceptions)> AnalyzeAsync(
        DiagnosticAnalyzer analyzer,
        string source,
        CancellationToken cancellationToken)
    {
        var compilation = Compile(source);
        var exceptions = new ConcurrentQueue<Exception>();
        var diagnostics = await compilation
            .WithAnalyzers([analyzer], new CompilationWithAnalyzersOptions(
                new AnalyzerOptions([]),
                onAnalyzerException: (exception, _, _) => exceptions.Enqueue(exception),
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false))
            .GetAnalyzerDiagnosticsAsync(cancellationToken);
        string[] errors = [.. compilation.GetDiagnostics(cancellationToken).Where(static d => d.Severity is DiagnosticSeverity.Error).Select(static d => d.Id).Distinct(StringComparer.Ordinal)];
        return (errors, [.. diagnostics.Select(static d => d.Id)], [.. exceptions]);
    }

    /// <summary>
    /// Checks a code fix on a marked snippet: the analyzer reports exactly the marked diagnostics; fixing the first
    /// diagnostic again and again until none is left gives <paramref name="fixedSource"/>, and so does one fix-all over
    /// the document; and the fixed source compiles, with no diagnostic of the analyzer left.
    /// </summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="fix">The code fix.</param>
    /// <param name="source">The marked source.</param>
    /// <param name="fixedSource">The exact text expected after the fix.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>A task that completes when the check passed.</returns>
    internal static async Task VerifyFixAsync(
        DiagnosticAnalyzer analyzer,
        CodeFixProvider fix,
        string source,
        string fixedSource,
        CancellationToken cancellationToken)
    {
        await VerifyAsync(analyzer, [source], cancellationToken);
        var (text, _) = ParseMarkup(source);

        var oneByOne = await FixOneByOneAsync(analyzer, fix, text, cancellationToken);
        Compare("Fixed one diagnostic at a time", fixedSource, oneByOne);

        var all = await FixAllAsync(analyzer, fix, text, cancellationToken);
        Compare("Fixed all diagnostics at once", fixedSource, all);

        await VerifyAsync(analyzer, [fixedSource], cancellationToken);
    }

    /// <summary>Fixes the first diagnostic of <paramref name="text"/> until none is left.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="fix">The code fix.</param>
    /// <param name="text">The source.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The fixed source.</returns>
    private static async Task<string> FixOneByOneAsync(DiagnosticAnalyzer analyzer, CodeFixProvider fix, string text, CancellationToken cancellationToken)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, text);
        for (var round = 0; round < 20; round++)
        {
            var diagnostics = await DiagnosticsOfAsync(analyzer, document, cancellationToken);
            if (diagnostics.IsEmpty)
            {
                return (await document.GetTextAsync(cancellationToken)).ToString();
            }

            var actions = new List<CodeAction>();
            var context = new CodeFixContext(document, diagnostics[0], (action, _) => actions.Add(action), cancellationToken);
            await fix.RegisterCodeFixesAsync(context);
            if (actions.Count is not 1)
            {
                throw new InvalidOperationException("Expected one code action, got " + actions.Count.ToString(CultureInfo.InvariantCulture));
            }

            document = await ApplyAsync(actions[0], document, cancellationToken);
        }

        throw new InvalidOperationException("The fix did not converge in 20 rounds.");
    }

    /// <summary>Fixes every diagnostic of <paramref name="text"/> with one fix-all over the document.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="fix">The code fix.</param>
    /// <param name="text">The source.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The fixed source.</returns>
    private static async Task<string> FixAllAsync(DiagnosticAnalyzer analyzer, CodeFixProvider fix, string text, CancellationToken cancellationToken)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, text);
        var diagnostics = await DiagnosticsOfAsync(analyzer, document, cancellationToken);
        var actions = new List<CodeAction>();
        await fix.RegisterCodeFixesAsync(new CodeFixContext(document, diagnostics[0], (action, _) => actions.Add(action), cancellationToken));

        var provider = fix.GetFixAllProvider()
            ?? throw new InvalidOperationException("The code fix has no fix-all provider.");
        var context = new FixAllContext(
            document,
            fix,
            FixAllScope.Document,
            actions[0].EquivalenceKey,
            fix.FixableDiagnosticIds,
            new KnownDiagnostics(diagnostics),
            cancellationToken);
        var action = await provider.GetFixAsync(context)
            ?? throw new InvalidOperationException("The fix-all provider made no code action.");
        var fixedDocument = await ApplyAsync(action, document, cancellationToken);
        return (await fixedDocument.GetTextAsync(cancellationToken)).ToString();
    }

    /// <summary>Applies a code action and returns the changed document.</summary>
    /// <param name="action">The code action.</param>
    /// <param name="document">The document it changes.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The document after the change.</returns>
    private static async Task<Document> ApplyAsync(CodeAction action, Document document, CancellationToken cancellationToken)
    {
        var operations = await action.GetOperationsAsync(cancellationToken);
        var solution = operations.OfType<ApplyChangesOperation>().Single().ChangedSolution;
        return solution.GetDocument(document.Id)!;
    }

    /// <summary>Runs the analyzer on the compilation of a document's project.</summary>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="document">The document.</param>
    /// <param name="cancellationToken">The test's token.</param>
    /// <returns>The diagnostics, in source order.</returns>
    private static async Task<ImmutableArray<Diagnostic>> DiagnosticsOfAsync(DiagnosticAnalyzer analyzer, Document document, CancellationToken cancellationToken)
    {
        var compilation = (await document.Project.GetCompilationAsync(cancellationToken))!;
        var diagnostics = await compilation.WithAnalyzers([analyzer]).GetAnalyzerDiagnosticsAsync(cancellationToken);
        return [.. diagnostics.OrderBy(static d => d.Location.SourceSpan.Start)];
    }

    /// <summary>Adds a project with one document to a workspace, with the references and options of the snippets.</summary>
    /// <param name="workspace">The workspace.</param>
    /// <param name="text">The source of the document.</param>
    /// <returns>The document.</returns>
    private static Document AddDocument(AdhocWorkspace workspace, string text)
    {
        var project = workspace.AddProject(ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Default,
            "Snippet",
            "Snippet",
            LanguageNames.CSharp,
            compilationOptions: CompilationOptions(),
            parseOptions: ParseOptions,
            metadataReferences: References(static _ => true)));
        return workspace.AddDocument(project.Id, "Test0.cs", SourceText.From(text));
    }

    /// <summary>Throws when the fixed text differs from the expected text, with both texts in the message.</summary>
    /// <param name="what">How the text was fixed.</param>
    /// <param name="expected">The expected text.</param>
    /// <param name="actual">The fixed text.</param>
    private static void Compare(string what, string expected, string actual)
    {
        if (!string.Equals(expected, actual, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(what + ", the text differs.\nExpected:\n" + expected + "\nActual:\n" + actual);
        }
    }

    /// <summary>Compiles <paramref name="source"/> against the assemblies of the test.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The compilation.</returns>
    internal static CSharpCompilation Compile(string source)
        => CSharpCompilation.Create(
            "Snippet",
            [CSharpSyntaxTree.ParseText(source, ParseOptions, "/0/Test0.cs")],
            References(static _ => true),
            CompilationOptions());

    /// <summary>Keeps every assembly except TUnit's and TracingAssertions'.</summary>
    /// <param name="fileName">The assembly's file name.</param>
    /// <returns>Whether to reference it.</returns>
    internal static bool WithoutTestLibraries(string fileName)
        => !fileName.StartsWith("TUnit", StringComparison.Ordinal) && !fileName.StartsWith("TracingAssertions", StringComparison.Ordinal);

    /// <summary>The options every snippet compiles with: a library, nullable reference types on.</summary>
    /// <returns>The options.</returns>
    private static CSharpCompilationOptions CompilationOptions()
        => new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);

    /// <summary>Throws when <paramref name="compilation"/> has errors.</summary>
    /// <param name="compilation">The compilation.</param>
    /// <param name="cancellationToken">The test's token.</param>
    private static void ThrowOnErrors(Compilation compilation, CancellationToken cancellationToken)
    {
        var errors = compilation.GetDiagnostics(cancellationToken).Where(static d => d.Severity is DiagnosticSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException("The snippet does not compile:\n" + string.Join('\n', errors));
        }
    }

    /// <summary>The metadata references that <paramref name="reference"/> keeps.</summary>
    /// <param name="reference">Selects the assemblies by file name.</param>
    /// <returns>The references.</returns>
    private static IEnumerable<MetadataReference> References(Func<string, bool> reference)
        => PlatformPaths
            .Zip(Platform.Value)
            .Where(pair => reference(Path.GetFileName(pair.First)))
            .Select(static pair => pair.Second);

    /// <summary>The severity a rule is reported with: its descriptor's default.</summary>
    /// <param name="analyzer">The analyzer that reports it.</param>
    /// <param name="id">The rule.</param>
    /// <returns>The severity.</returns>
    private static DiagnosticSeverity Severity(DiagnosticAnalyzer analyzer, string id)
        => analyzer.SupportedDiagnostics.Single(d => string.Equals(d.Id, id, StringComparison.Ordinal)).DefaultSeverity;

    /// <summary>Describes a diagnostic for the comparison.</summary>
    /// <param name="id">The rule.</param>
    /// <param name="severity">The severity.</param>
    /// <param name="path">The file.</param>
    /// <param name="span">The span.</param>
    /// <returns>The description.</returns>
    private static string Describe(string id, DiagnosticSeverity severity, string path, TextSpan span)
        => string.Create(CultureInfo.InvariantCulture, $"{path}[{span.Start}..{span.End}) {id} {severity}");

    /// <summary>Removes the markers from a marked source and returns the marked spans.</summary>
    /// <param name="markup">The marked source.</param>
    /// <returns>The source and the marks.</returns>
    private static (string Text, List<(string Id, TextSpan Span)> Marks) ParseMarkup(string markup)
    {
        var text = new StringBuilder();
        var open = new Stack<(string Id, int Start)>();
        var marks = new List<(string Id, TextSpan Span)>();
        var i = 0;
        while (i < markup.Length)
        {
            if (string.CompareOrdinal(markup, i, "{|", 0, 2) == 0)
            {
                var colon = i + markup.AsSpan(i).IndexOf(':');
                open.Push((markup[(i + 2)..colon], text.Length));
                i = colon + 1;
            }
            else if (string.CompareOrdinal(markup, i, "|}", 0, 2) == 0)
            {
                var (id, start) = open.Pop();
                marks.Add((id, TextSpan.FromBounds(start, text.Length)));
                i += 2;
            }
            else
            {
                text.Append(markup[i]);
                i++;
            }
        }

        return (text.ToString(), marks);
    }

    /// <summary>Hands a fix-all the diagnostics found before it.</summary>
    /// <param name="diagnostics">The diagnostics of the document.</param>
    private sealed class KnownDiagnostics(ImmutableArray<Diagnostic> diagnostics) : FixAllContext.DiagnosticProvider
    {
        /// <inheritdoc/>
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        /// <inheritdoc/>
        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        /// <inheritdoc/>
        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<Diagnostic>>([]);
    }
}
