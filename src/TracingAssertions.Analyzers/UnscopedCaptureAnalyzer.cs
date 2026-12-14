using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace TracingAssertions.Analyzers;

/// <summary>
/// Reports <c>TRACEA002</c> (info) at the capture given to TUnit's <c>Assert.That</c> when <c>HasSpan</c>,
/// <c>HasNoSpan</c> or <c>HasSpanCount</c> follows it in the chain (also after <c>.And</c> or <c>.Or</c>, once per
/// <c>Assert.That</c>), the capture is a <see langword="using"/> local of the same member declared with
/// <c>SpanCapture.ForSource(...)</c> or <c>SpanCapture.ForSources(...)</c> as its value, the member never calls
/// <c>InCurrentTrace()</c> on it, and the member is a test TUnit may run in parallel with the others (see
/// <see cref="TracingSymbols.MayRunInParallel"/>). A capture created elsewhere (a field, a parameter, a helper's result)
/// is left alone: the analyzer cannot see whether it is scoped.
/// </summary>
/// <remarks>The additional location of the diagnostic is the <c>ForSource</c> or <c>ForSources</c> call that creates the
/// capture: its code fix appends <c>.InCurrentTrace()</c> there, as the documentation recommends, so every assertion on
/// the capture sees only the test's trace.</remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnscopedCaptureAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The capture assertions that read the whole capture.</summary>
    private static readonly ImmutableHashSet<string> WholeCaptureAssertions =
        ImmutableHashSet.Create(StringComparer.Ordinal, "HasSpan", "HasNoSpan", "HasSpanCount");

    /// <summary>The factories of <c>SpanCapture</c>, which create a capture that is not scoped.</summary>
    private static readonly ImmutableHashSet<string> Factories = ImmutableHashSet.Create(StringComparer.Ordinal, "ForSource", "ForSources");

    /// <inheritdoc/>
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [TracingDiagnostics.UnscopedCapture];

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
            if (symbols.SpanCaptureAssertions is null || symbols.LimitsParallelism(start.Compilation.Assembly.GetAttributes()))
            {
                return;
            }

            start.RegisterOperationBlockStartAction(block =>
            {
                if (block.OwningSymbol is not IMethodSymbol method || !symbols.MayRunInParallel(method))
                {
                    return;
                }

                var member = new MemberCaptures(symbols);
                block.RegisterOperationAction(
                    operation => _ = operation.Operation.Accept(member, argument: null),
                    OperationKind.VariableDeclarator,
                    OperationKind.Invocation);
                block.RegisterOperationBlockEndAction(member.Report);
            });
        });
    }

    /// <summary>The captures of one member and the whole-capture assertions on them.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    private sealed class MemberCaptures(TracingSymbols symbols) : OperationVisitor<object?, object?>
    {
        /// <summary>The <see langword="using"/> locals declared with an unscoped capture, with the call that creates it;
        /// operation actions of one member may run concurrently.</summary>
        private readonly ConcurrentDictionary<ILocalSymbol, IInvocationOperation> _unscoped = new(SymbolEqualityComparer.Default);

        /// <summary>The locals the member calls <c>InCurrentTrace()</c> on.</summary>
        private readonly ConcurrentDictionary<ILocalSymbol, bool> _scoped = new(SymbolEqualityComparer.Default);

        /// <summary>The <c>Assert.That</c> calls followed by a whole-capture assertion, with the local they assert on.</summary>
        private readonly ConcurrentDictionary<IInvocationOperation, ILocalSymbol> _assertions = new();

        /// <summary>Records a <see langword="using"/> local whose value is a capture that <c>ForSource</c> or
        /// <c>ForSources</c> creates. A <see langword="using"/> local cannot be assigned again, so that value is the one
        /// every assertion on it sees.</summary>
        /// <param name="operation">The declarator.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitVariableDeclarator(IVariableDeclaratorOperation operation, object? argument)
        {
            if (operation.Symbol.IsUsing
                && operation.Initializer is { } initializer
                && TracingSymbols.SkipConversions(initializer.Value) is IInvocationOperation call
                && Factories.Contains(call.TargetMethod.Name)
                && TracingSymbols.Is(call.TargetMethod.ContainingType, symbols.SpanCapture))
            {
                _unscoped[operation.Symbol] = call;
            }

            return null;
        }

        /// <summary>Records an <c>InCurrentTrace()</c> call on a local, and a <c>HasSpan</c>, <c>HasNoSpan</c> or
        /// <c>HasSpanCount</c> on <c>Assert.That(local)</c>.</summary>
        /// <param name="operation">The invocation.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitInvocation(IInvocationOperation operation, object? argument)
        {
            var method = operation.TargetMethod;
            if (string.Equals(method.Name, "InCurrentTrace", StringComparison.Ordinal) && TracingSymbols.Is(method.ContainingType, symbols.SpanCapture))
            {
                if (operation.Instance is ILocalReferenceOperation scoped)
                {
                    _scoped[scoped.Local] = true;
                }
            }
            else if (WholeCaptureAssertions.Contains(method.Name)
                && TracingSymbols.Is(method.ContainingType, symbols.SpanCaptureAssertions)
                && AssertThatOf(operation) is { } that
                && TracingSymbols.SkipConversions(TracingSymbols.Argument(that, 0).Value) is ILocalReferenceOperation local)
            {
                _assertions[that] = local.Local;
            }

            return null;
        }

        /// <summary>Reports each <c>Assert.That</c> on a capture that is created unscoped and never scoped, in source
        /// order.</summary>
        /// <param name="context">The context of the member's end.</param>
        public void Report(OperationBlockAnalysisContext context)
        {
            foreach (var pair in _assertions.OrderBy(static pair => pair.Key.Syntax.SpanStart))
            {
                if (_unscoped.TryGetValue(pair.Value, out var creation) && !_scoped.ContainsKey(pair.Value))
                {
                    IEnumerable<Location> creationLocation = [creation.Syntax.GetLocation()];
                    context.ReportDiagnostic(Diagnostic.Create(
                        TracingDiagnostics.UnscopedCapture,
                        TracingSymbols.Argument(pair.Key, 0).Value.Syntax.GetLocation(),
                        creationLocation,
                        pair.Value.Name));
                }
            }
        }

        /// <summary>Walks an assertion chain down to the <c>Assert.That</c> it starts with: through the receivers of the
        /// assertions and through <c>.And</c> and <c>.Or</c>. A loop, not recursion, so a long chain costs no stack.</summary>
        /// <param name="assertion">An assertion of the chain.</param>
        /// <returns>The <c>Assert.That</c> call, or <see langword="null"/> when the chain starts with something else.</returns>
        private IInvocationOperation? AssertThatOf(IInvocationOperation assertion)
        {
            var current = TracingSymbols.Receiver(assertion);
            while (current is not null)
            {
                switch (TracingSymbols.SkipConversions(current))
                {
                    case IInvocationOperation call when symbols.IsAssertThat(call):
                        return call;
                    case IInvocationOperation call:
                        current = TracingSymbols.Receiver(call);
                        break;
                    case IPropertyReferenceOperation property:
                        current = property.Instance;
                        break;
                    default:
                        return null;
                }
            }

            return null;
        }
    }
}
