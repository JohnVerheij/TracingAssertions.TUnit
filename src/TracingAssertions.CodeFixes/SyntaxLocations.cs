using System.Linq;
using Microsoft.CodeAnalysis;

namespace TracingAssertions.CodeFixes;

/// <summary>Finds the nodes a diagnostic points at, by their locations.</summary>
internal static class SyntaxLocations
{
    /// <summary>Gets the outermost node of type <typeparamref name="TNode"/> whose span is the span of
    /// <paramref name="location"/>.</summary>
    /// <typeparam name="TNode">The type of the node.</typeparam>
    /// <param name="root">The root of the document's tree.</param>
    /// <param name="location">A location the analyzer reported, in that tree.</param>
    /// <returns>The node.</returns>
    public static TNode NodeAt<TNode>(SyntaxNode root, Location location)
        where TNode : SyntaxNode
        => root.DescendantNodes(location.SourceSpan).OfType<TNode>().First(node => node.Span == location.SourceSpan);
}
