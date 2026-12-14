using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace TracingAssertions.Analyzers;

/// <summary>
/// Reports <c>TRACEA001</c> (info) for two adjacent statements of a block or a switch section, in either order, with
/// nothing but white space inside them and between them (no comment or directive), on the same span expression
/// <c>S</c>: <c>await Assert.That(S).HasStatus(ActivityStatusCode.Error);</c> and
/// <c>await Assert.That(S.StatusDescription).IsEqualTo(d);</c> (also <c>S!.StatusDescription</c> and
/// <c>S?.StatusDescription</c>), where nothing is chained after either assertion, <c>d</c> is a single positional string
/// argument known not to be <see langword="null"/> (see <see cref="IsNotNullString"/>), and <c>S</c> is free of side
/// effects: a local, a parameter, <see langword="this"/>, or a field or property (not an indexer) of one of those or of
/// a type. The two <c>S</c> are compared as syntax, without the parentheses and <c>!</c> around them. Its code fix makes
/// them one <c>await Assert.That(S).HasErrorStatus(d);</c>.
/// </summary>
/// <remarks>The diagnostic covers both statements. Its additional locations, in this order, are the <c>HasStatus</c>
/// statement, the <c>IsEqualTo</c> statement, the name <c>HasStatus</c>, the argument list of <c>HasStatus</c> and the
/// argument list of <c>IsEqualTo</c>: the code fix takes the nodes from there.</remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ErrorStatusInTwoStepsAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The value of <c>ActivityStatusCode.Error</c>.</summary>
    private const int ErrorStatus = 2;

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [TracingDiagnostics.ErrorStatusInTwoSteps];

    /// <inheritdoc/>
    public override void Initialize(AnalysisContext context)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = TracingSymbols.Create(start.Compilation);
            if (symbols.SpanAssertions is null)
            {
                return;
            }

            start.RegisterSyntaxNodeAction(node => Analyze(node, symbols), SyntaxKind.Block, SyntaxKind.SwitchSection);
        });
    }

    /// <summary>One of the two assertions: the status, or the status description.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="isStatus">Whether it asserts the status (<c>HasStatus</c>) rather than the description.</param>
    /// <param name="span">The span expression. An operation's syntax holds no parentheses or <c>!</c> around it, so
    /// <c>(span)</c>, <c>span!</c> and <c>span</c> compare equal.</param>
    /// <param name="name">The name of the assertion method.</param>
    /// <param name="arguments">The argument list of the assertion method.</param>
    private sealed class Step(StatementSyntax statement, bool isStatus, SyntaxNode span, SimpleNameSyntax name, ArgumentListSyntax arguments)
    {
        /// <summary>Gets the statement.</summary>
        public StatementSyntax Statement { get; } = statement;

        /// <summary>Gets a value indicating whether the statement asserts the status rather than the description.</summary>
        public bool IsStatus { get; } = isStatus;

        /// <summary>Gets the span expression.</summary>
        public SyntaxNode Span { get; } = span;

        /// <summary>Gets the name of the assertion method.</summary>
        public SimpleNameSyntax Name { get; } = name;

        /// <summary>Gets the argument list of the assertion method.</summary>
        public ArgumentListSyntax Arguments { get; } = arguments;

        /// <summary>Whether this step and <paramref name="next"/>, the statement right after it, are the two steps of one
        /// check: one of each kind, on the same span, with nothing but white space inside them and between them.</summary>
        /// <param name="next">The step of the next statement.</param>
        /// <returns>Whether they make a pair.</returns>
        public bool PairsWith(Step next)
            => IsStatus != next.IsStatus
                && SyntaxFactory.AreEquivalent(Span, next.Span)
                && HasOnlyWhiteSpace(Statement, next.Statement);

        /// <summary>Whether the trivia from the start of <paramref name="first"/> to the end of <paramref name="last"/> is
        /// all white space and line breaks: no comment or directive inside either statement or between them, which the
        /// merged statement would lose. The leading trivia of the first and the trailing trivia of the last are outside
        /// that range; the fix keeps them.</summary>
        /// <param name="first">The first statement.</param>
        /// <param name="last">The statement right after it.</param>
        /// <returns>Whether nothing but white space is there.</returns>
        private static bool HasOnlyWhiteSpace(StatementSyntax first, StatementSyntax last)
        {
            var range = TextSpan.FromBounds(first.SpanStart, last.Span.End);
            return first.DescendantTrivia().Concat(last.DescendantTrivia())
                .Where(trivia => range.Contains(trivia.Span))
                .All(static trivia => trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia));
        }
    }

    /// <summary>Reports each pair of adjacent statements that check an error status in two steps. A statement is in one
    /// pair at most: of three steps in a row, the first two pair.</summary>
    /// <param name="context">The context of the block or switch section, whose statements are its statement children.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    private static void Analyze(SyntaxNodeAnalysisContext context, TracingSymbols symbols)
    {
        Step? previous = null;
        foreach (var statement in context.Node.ChildNodes().OfType<StatementSyntax>())
        {
            var step = Parse(statement, context.SemanticModel, symbols, context.CancellationToken);
            if (previous is not null && step is not null && previous.PairsWith(step))
            {
                Report(context, previous, step);
                step = null;
            }

            previous = step;
        }
    }

    /// <summary>Reports a pair, over both statements.</summary>
    /// <param name="context">The context of the block or switch section.</param>
    /// <param name="first">The step of the first statement.</param>
    /// <param name="last">The step of the statement after it.</param>
    private static void Report(SyntaxNodeAnalysisContext context, Step first, Step last)
    {
        var (status, description) = first.IsStatus ? (first, last) : (last, first);
        IEnumerable<Location> nodes =
        [
            status.Statement.GetLocation(),
            description.Statement.GetLocation(),
            status.Name.GetLocation(),
            status.Arguments.GetLocation(),
            description.Arguments.GetLocation(),
        ];
        context.ReportDiagnostic(Diagnostic.Create(
            TracingDiagnostics.ErrorStatusInTwoSteps,
            Location.Create(first.Statement.SyntaxTree, TextSpan.FromBounds(first.Statement.SpanStart, last.Statement.Span.End)),
            nodes,
            first.Span.ToString()));
    }

    /// <summary>Reads a statement as one of the two steps: <c>await Assert.That(...).HasStatus(...);</c> or
    /// <c>await Assert.That(...).IsEqualTo(...);</c>, with nothing chained after the assertion.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="model">The semantic model of its tree.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>The step, or <see langword="null"/> when the statement is neither.</returns>
    private static Step? Parse(StatementSyntax statement, SemanticModel model, TracingSymbols symbols, CancellationToken cancellationToken)
    {
        if (AwaitedAssertion(statement) is not { } assertion
            || model.GetOperation(assertion.Invocation, cancellationToken) is not IInvocationOperation call
            || model.GetOperation(assertion.Access.Expression, cancellationToken) is not IInvocationOperation that
            || !symbols.IsAssertThat(that))
        {
            return null;
        }

        var value = TracingSymbols.SkipConversions(TracingSymbols.Argument(that, 0).Value);
        var isStatus = string.Equals(assertion.Access.Name.Identifier.ValueText, "HasStatus", StringComparison.Ordinal);
        var span = isStatus
            ? StatusSpan(call, value, symbols)
            : DescriptionSpan(call, value, assertion.Invocation.ArgumentList, model, symbols, cancellationToken);
        return span is not null && IsFreeOfSideEffects(span)
            ? new Step(statement, isStatus, span.Syntax, assertion.Access.Name, assertion.Invocation.ArgumentList)
            : null;
    }

    /// <summary>Reads the syntax of a statement that awaits a <c>HasStatus</c> or an <c>IsEqualTo</c> called on
    /// something, such as <c>await Assert.That(span).HasStatus(ActivityStatusCode.Error);</c>.</summary>
    /// <param name="statement">The statement.</param>
    /// <returns>The awaited call and its member access, or <see langword="null"/> for another statement.</returns>
    private static (InvocationExpressionSyntax Invocation, MemberAccessExpressionSyntax Access)? AwaitedAssertion(StatementSyntax statement)
    {
        if (statement is ExpressionStatementSyntax { Expression: AwaitExpressionSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } invocation } }
            && IsStepName(access.Name.Identifier.ValueText))
        {
            return (invocation, access);
        }

        return null;
    }

    /// <summary>Whether <paramref name="name"/> is the name of one of the two steps.</summary>
    /// <param name="name">The name of the called method.</param>
    /// <returns>Whether it is <c>HasStatus</c> or <c>IsEqualTo</c>.</returns>
    private static bool IsStepName(string name)
        => string.Equals(name, "HasStatus", StringComparison.Ordinal) || string.Equals(name, "IsEqualTo", StringComparison.Ordinal);

    /// <summary>Gets the span <c>S</c> of <c>Assert.That(S).HasStatus(ActivityStatusCode.Error)</c>.</summary>
    /// <param name="call">The <c>HasStatus</c> call.</param>
    /// <param name="value">The value given to <c>Assert.That</c>, after conversions.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <returns>The operation of <c>S</c>, or <see langword="null"/> for another call or another status.</returns>
    private static IOperation? StatusSpan(IInvocationOperation call, IOperation value, TracingSymbols symbols)
        => TracingSymbols.Is(call.TargetMethod.ContainingType, symbols.SpanAssertions)
            && TracingSymbols.Argument(call, 1).Value.ConstantValue is { HasValue: true, Value: ErrorStatus }
                ? value
                : null;

    /// <summary>Gets the span <c>S</c> of <c>Assert.That(S.StatusDescription).IsEqualTo(d)</c>, also with <c>S!</c> or
    /// <c>S?.</c>: TUnit's <c>IsEqualTo</c> with one positional argument, a string known not to be
    /// <see langword="null"/>, as <c>HasErrorStatus</c> takes. TUnit compares strings ordinally by default, as
    /// <c>HasErrorStatus</c> does.</summary>
    /// <param name="call">The <c>IsEqualTo</c> call.</param>
    /// <param name="value">The value given to <c>Assert.That</c>, after conversions.</param>
    /// <param name="arguments">The argument list of the call.</param>
    /// <param name="model">The semantic model of its tree.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>The operation of <c>S</c>, or <see langword="null"/> for another call or another value.</returns>
    private static IOperation? DescriptionSpan(
        IInvocationOperation call,
        IOperation value,
        ArgumentListSyntax arguments,
        SemanticModel model,
        TracingSymbols symbols,
        CancellationToken cancellationToken)
        => TracingSymbols.IsTUnitAssertion(call.TargetMethod) && IsOneNotNullString(call, arguments, model, symbols, cancellationToken)
            ? DescribedSpan(value, symbols)
            : null;

    /// <summary>Whether the argument list of an <c>IsEqualTo</c> call holds one positional argument that is a string
    /// known not to be <see langword="null"/>.</summary>
    /// <param name="call">The call. Its argument written in the list is the one whose value is written inside that
    /// argument; the others are the receiver and the caller-expression argument the compiler supplies, whose values span
    /// more. The argument's own syntax does not tell: with <c>expected!</c> it is the name, not the argument.</param>
    /// <param name="arguments">The argument list.</param>
    /// <param name="model">The semantic model of its tree.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="cancellationToken">The analysis's token.</param>
    /// <returns>Whether it does.</returns>
    private static bool IsOneNotNullString(
        IInvocationOperation call,
        ArgumentListSyntax arguments,
        SemanticModel model,
        TracingSymbols symbols,
        CancellationToken cancellationToken)
        => arguments.Arguments.Count is 1
            && arguments.Arguments[0].NameColon is null
            && IsNotNullString(
                call.Arguments.First(argument => arguments.Arguments[0].Span.Contains(argument.Value.Syntax.Span)).Value,
                model.GetTypeInfo(arguments.Arguments[0].Expression, cancellationToken),
                symbols);

    /// <summary>Gets the span whose <c>StatusDescription</c> <paramref name="value"/> reads: <c>S.StatusDescription</c>,
    /// <c>S!.StatusDescription</c> or <c>S?.StatusDescription</c>.</summary>
    /// <param name="value">The value given to <c>Assert.That</c>, after conversions.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <returns>The operation of <c>S</c>, or <see langword="null"/> for another value.</returns>
    private static IOperation? DescribedSpan(IOperation value, TracingSymbols symbols) => value switch
    {
        IPropertyReferenceOperation { Instance: { } span } property when TracingSymbols.Is(property.Property, symbols.StatusDescription) => span,
        IConditionalAccessOperation { WhenNotNull: IPropertyReferenceOperation property } access when TracingSymbols.Is(property.Property, symbols.StatusDescription) => access.Operation,
        _ => null,
    };

    /// <summary>
    /// Whether the expected description is a string known not to be <see langword="null"/>: a <see langword="null"/>
    /// argument passes <c>IsEqualTo</c> on a span without a description and throws in <c>HasErrorStatus</c>. Known means
    /// a constant that is not <see langword="null"/>, or a value whose nullable flow state is not-null. With nullable
    /// reference types off the state is none, which proves nothing. A parameter of a test is known only when every row
    /// of the test gives it a string (see <see cref="TracingSymbols.IsAlwaysGivenAString"/>): its declared type says
    /// nothing of what the data sources pass (<c>[Arguments(null)]</c> fills a <see langword="string"/> parameter with
    /// <see langword="null"/>), and it must not be maybe <see langword="null"/> either, or the merged call would warn.
    /// </summary>
    /// <param name="expected">The operation of the argument.</param>
    /// <param name="type">The type information of the argument, with its flow state.</param>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <returns>Whether it is a string known not to be <see langword="null"/>.</returns>
    private static bool IsNotNullString(IOperation expected, TypeInfo type, TracingSymbols symbols)
    {
        if (type.Type is not { SpecialType: SpecialType.System_String })
        {
            return false;
        }

        if (expected.ConstantValue.HasValue)
        {
            return expected.ConstantValue.Value is not null;
        }

        var state = type.Nullability.FlowState;
        return TracingSymbols.SkipConversions(expected) is IParameterReferenceOperation reference && symbols.IsTest(reference.Parameter.ContainingSymbol)
            ? state is not NullableFlowState.MaybeNull && symbols.IsAlwaysGivenAString(reference.Parameter)
            : state is NullableFlowState.NotNull;
    }

    /// <summary>Whether reading <paramref name="operation"/> twice gives the same value without side effects: a local, a
    /// parameter, <see langword="this"/>, or a chain of fields and properties (not indexers) on one of those or on a
    /// type. A loop, not recursion, so a long chain costs no stack.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>Whether it is free of side effects.</returns>
    private static bool IsFreeOfSideEffects(IOperation operation)
    {
        var current = TracingSymbols.SkipConversions(operation);
        while (true)
        {
            IOperation? instance;
            if (current is IFieldReferenceOperation field)
            {
                instance = field.Instance;
            }
            else if (current is IPropertyReferenceOperation { Arguments.IsEmpty: true } property)
            {
                instance = property.Instance;
            }
            else
            {
                return current is ILocalReferenceOperation or IParameterReferenceOperation or IInstanceReferenceOperation;
            }

            if (instance is null)
            {
                return true;
            }

            current = TracingSymbols.SkipConversions(instance);
        }
    }
}
