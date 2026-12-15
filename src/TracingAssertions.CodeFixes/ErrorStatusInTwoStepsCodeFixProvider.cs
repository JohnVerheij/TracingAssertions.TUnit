using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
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
/// Fixes <c>TRACEA001</c>: the two statements become one <c>await Assert.That(S).HasErrorStatus(d);</c>, built from the
/// <c>HasStatus</c> statement with the name <c>HasErrorStatus</c> (any type arguments kept) and the argument list of the
/// <c>IsEqualTo</c>, in the place of the first of the two statements, with that statement's leading trivia and the last
/// one's trailing trivia. Nothing but white space is inside the two statements or between them (the analyzer checks),
/// so no comment or directive is lost.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ErrorStatusInTwoStepsCodeFixProvider))]
[Shared]
public sealed class ErrorStatusInTwoStepsCodeFixProvider : CodeFixProvider
{
    /// <summary>The title of the code action, also its equivalence key.</summary>
    private const string Title = "Assert the status with HasErrorStatus";

    /// <inheritdoc/>
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [TracingDiagnostics.ErrorStatusInTwoStepsId];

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

    /// <summary>Merges the two statements of each diagnostic, each from the original tree. The edits do not overlap: the
    /// analyzer reports a statement in one pair at most, and no pair inside another, because each call of a pair has one
    /// argument, a constant or a read of a local, a parameter, a field or a property, so neither statement can hold a
    /// lambda with a pair in it.</summary>
    /// <param name="editor">The editor of the document.</param>
    /// <param name="diagnostics">The diagnostics to fix.</param>
    /// <returns>The fixed document.</returns>
    private static Document Fix(DocumentEditor editor, ImmutableArray<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Merge(editor, diagnostic.AdditionalLocations);
        }

        return editor.GetChangedDocument();
    }

    /// <summary>Replaces the first statement of a pair with the merged one and removes the other.</summary>
    /// <param name="editor">The editor of the document.</param>
    /// <param name="locations">The additional locations of the diagnostic: the <c>HasStatus</c> statement, the
    /// <c>IsEqualTo</c> statement, the name <c>HasStatus</c>, the argument list of <c>HasStatus</c> and the argument list
    /// of <c>IsEqualTo</c>.</param>
    private static void Merge(DocumentEditor editor, IReadOnlyList<Location> locations)
    {
        var root = editor.OriginalRoot;
        var status = SyntaxLocations.NodeAt<StatementSyntax>(root, locations[0]);
        var description = SyntaxLocations.NodeAt<StatementSyntax>(root, locations[1]);
        var name = SyntaxLocations.NodeAt<SimpleNameSyntax>(root, locations[2]);
        var statusArguments = SyntaxLocations.NodeAt<ArgumentListSyntax>(root, locations[3]);
        var descriptionArguments = SyntaxLocations.NodeAt<ArgumentListSyntax>(root, locations[4]);
        var (first, last) = status.SpanStart < description.SpanStart ? (status, description) : (description, status);

        var renamed = name.ReplaceToken(name.Identifier, SyntaxFactory.Identifier("HasErrorStatus").WithTriviaFrom(name.Identifier));
        var merged = status
            .ReplaceNodes<StatementSyntax, SyntaxNode>([name, statusArguments], (original, _) => original == name ? renamed : descriptionArguments)
            .WithLeadingTrivia(first.GetLeadingTrivia())
            .WithTrailingTrivia(last.GetTrailingTrivia());
        editor.ReplaceNode(first, merged);
        editor.RemoveNode(last, SyntaxRemoveOptions.KeepNoTrivia);
    }
}
