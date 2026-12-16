using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using TracingAssertions.Analyzers;

namespace TracingAssertions.CodeFixes;

/// <summary>
/// Fixes <c>TRACEA002</c>: appends <c>.InCurrentTrace()</c> to the <c>SpanCapture.ForSource(...)</c> or
/// <c>SpanCapture.ForSources(...)</c> call that creates the capture, so the capture keeps only the spans of the test's
/// trace and every read of it, not only the reported one, is scoped. The fix scopes the capture where it is
/// created, not at the assertion: <c>InCurrentTrace()</c> throws when a capture is scoped twice, and called after the
/// work with no current activity it starts a new trace, which holds none of the spans the work emitted.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(UnscopedCaptureCodeFixProvider))]
[Shared]
public sealed class UnscopedCaptureCodeFixProvider : CodeFixProvider
{
    /// <summary>The title of the code action, also its equivalence key.</summary>
    private const string Title = "Scope the capture to the test's trace with InCurrentTrace()";

    /// <inheritdoc/>
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [TracingDiagnostics.UnscopedCaptureId];

    /// <inheritdoc/>
    public override FixAllProvider GetFixAllProvider() => FixAllProvider.Create(FixAllAsync);

    /// <inheritdoc/>
    public override Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            context.RegisterCodeFix(
                CodeAction.Create(Title, cancellationToken => FixAsync(context.Document, diagnostic, cancellationToken), Title),
                diagnostic);
        }

        return Task.CompletedTask;
    }

    /// <summary>Fixes one diagnostic.</summary>
    /// <param name="document">The document.</param>
    /// <param name="diagnostic">The diagnostic.</param>
    /// <param name="cancellationToken">The fix's token.</param>
    /// <returns>The fixed document.</returns>
    private static async Task<Document> FixAsync(Document document, Diagnostic diagnostic, CancellationToken cancellationToken)
    {
        var editor = await DocumentEditor.CreateAsync(document, cancellationToken).ConfigureAwait(false);
        return Fix(editor, [diagnostic]);
    }

    /// <summary>Fixes every diagnostic of a document in one edit.</summary>
    /// <param name="context">The context of the fix-all.</param>
    /// <param name="document">The document.</param>
    /// <param name="diagnostics">Its diagnostics.</param>
    /// <returns>The fixed document.</returns>
    private static async Task<Document?> FixAllAsync(FixAllContext context, Document document, ImmutableArray<Diagnostic> diagnostics)
    {
        var editor = await DocumentEditor.CreateAsync(document, context.CancellationToken).ConfigureAwait(false);
        return Fix(editor, diagnostics);
    }

    /// <summary>Scopes the capture of each diagnostic, once per capture: several reads of one capture point at the
    /// same creation. A creation can sit inside the argument of another one (in a lambda that the argument holds); the
    /// outer one is scoped as the inner edit left it, so one fix-all keeps both.</summary>
    /// <param name="editor">The editor of the document.</param>
    /// <param name="diagnostics">The diagnostics to fix.</param>
    /// <returns>The fixed document.</returns>
    private static Document Fix(DocumentEditor editor, ImmutableArray<Diagnostic> diagnostics)
    {
        var root = editor.OriginalRoot;
        var factoryCalls = diagnostics
            .Select(static diagnostic => diagnostic.AdditionalLocations[0])
            .Distinct()
            .Select(creation => SyntaxLocations.NodeAt<ExpressionSyntax>(root, creation));
        return editor.OriginalDocument.WithSyntaxRoot(root.ReplaceNodes(factoryCalls, static (_, rewritten) => Scope(rewritten)));
    }

    /// <summary>Appends <c>.InCurrentTrace()</c> to a factory call, with the call's trailing trivia after it.</summary>
    /// <param name="factoryCall">The <c>ForSource</c> or <c>ForSources</c> call, with the factory calls inside it already
    /// scoped.</param>
    /// <returns>The scoped call.</returns>
    private static InvocationExpressionSyntax Scope(ExpressionSyntax factoryCall)
        => SyntaxFactory.InvocationExpression(SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                factoryCall.WithoutTrailingTrivia(),
                SyntaxFactory.IdentifierName("InCurrentTrace")))
            .WithTrailingTrivia(factoryCall.GetTrailingTrivia());
}
