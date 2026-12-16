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
/// Reports <c>TRACEA002</c> (info) at each read of a whole capture: the capture given to TUnit's <c>Assert.That</c>
/// when <c>HasSpan</c>, <c>HasNoSpan</c> or <c>HasSpanCount</c> follows it in the chain (also after <c>.And</c> or
/// <c>.Or</c>, once per <c>Assert.That</c>), the capture whose <c>Captured</c> or <c>FindByOperationName(...)</c> the
/// code reads, and the capture given to <c>SpanTreeRenderer.Render</c>. It reports when the capture is a
/// <see langword="using"/> local of the same member, of the type <c>SpanCapture</c>, declared with
/// <c>SpanCapture.ForSource(name)</c> or <c>SpanCapture.ForSources(names)</c> as its value, the member never calls
/// <c>InCurrentTrace()</c> on it and does not hand it on, and the member is a test TUnit may run in parallel with the
/// others (see <see cref="TestParallelism.MayRunInParallel"/>).
/// </summary>
/// <remarks>
/// <para>Left alone: a capture created with a sampling overload (<c>ForSource(name, sampling)</c>,
/// <c>ForSources(sampling, names)</c>), which marks a test that works outside the test's trace on purpose; a capture
/// created elsewhere (a field, a parameter, a helper's result), whose scope the analyzer cannot see; and a capture the
/// member passes to a method that is not TUnit's or TracingAssertions', copies to another variable, or uses in any other
/// way than a member access or such a call, since a helper could scope it. <c>capture?.InCurrentTrace()</c> is such a
/// use.</para>
/// <para>The additional location of the diagnostic is the <c>ForSource</c> or <c>ForSources</c> call that creates the
/// capture: its code fix appends <c>.InCurrentTrace()</c> there, as the documentation recommends, so every read of the
/// capture sees only the test's trace.</para>
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class UnscopedCaptureAnalyzer : DiagnosticAnalyzer
{
    /// <summary>The capture assertions that read the whole capture.</summary>
    private static readonly ImmutableHashSet<string> WholeCaptureAssertions =
        ImmutableHashSet.Create(StringComparer.Ordinal, "HasSpan", "HasNoSpan", "HasSpanCount");

    /// <summary>The members of <c>SpanCapture</c> that read the whole capture.</summary>
    private static readonly ImmutableHashSet<string> WholeCaptureMembers = ImmutableHashSet.Create(StringComparer.Ordinal, "Captured", "FindByOperationName");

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
            if (symbols.SpanCaptureAssertions is null || symbols.HasNotInParallel(start.Compilation.Assembly.GetAttributes()))
            {
                return;
            }

            var parallelism = new TestParallelism(symbols, start.Compilation.Assembly);
            start.RegisterOperationBlockStartAction(block =>
            {
                if (block.OwningSymbol is not IMethodSymbol method || !symbols.IsTest(method))
                {
                    return;
                }

                var member = new MemberCaptures(symbols);
                block.RegisterOperationAction(
                    operation => _ = operation.Operation.Accept(member, argument: null),
                    OperationKind.VariableDeclarator,
                    OperationKind.Invocation,
                    OperationKind.LocalReference);
                block.RegisterOperationBlockEndAction(end => member.Report(end, parallelism, method));
            });
        });
    }

    /// <summary>How a member uses a capture at one reference.</summary>
    private enum Use
    {
        /// <summary>A use that neither reads the whole capture nor can scope it, such as <c>Assert.That(capture)</c>.</summary>
        Other,

        /// <summary>A read of the whole capture: <c>Captured</c>, <c>FindByOperationName(...)</c> or
        /// <c>SpanTreeRenderer.Render(capture)</c>.</summary>
        WholeCaptureRead,

        /// <summary><c>InCurrentTrace()</c> on it, or a use the analyzer cannot follow (a call of another method, a copy):
        /// the capture is left alone.</summary>
        LeftAlone,
    }

    /// <summary>The captures of one member and the reads of the whole capture on them.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    private sealed class MemberCaptures(TracingSymbols symbols) : OperationVisitor<object?, object?>
    {
        /// <summary>The <see langword="using"/> locals declared with an unscoped capture, with the call that creates it;
        /// operation actions of one member may run concurrently.</summary>
        private readonly ConcurrentDictionary<ILocalSymbol, IInvocationOperation> _unscoped = new(SymbolEqualityComparer.Default);

        /// <summary>The locals the member scopes or uses in a way the analyzer cannot follow.</summary>
        private readonly ConcurrentDictionary<ILocalSymbol, bool> _leftAlone = new(SymbolEqualityComparer.Default);

        /// <summary>The syntax of each read of a whole capture, where it is reported, with the local it reads.</summary>
        private readonly ConcurrentDictionary<SyntaxNode, ILocalSymbol> _reads = new();

        /// <summary>Records a <see langword="using"/> local whose value is a capture that <c>ForSource</c> or
        /// <c>ForSources</c> creates without a sampling result. A <see langword="using"/> local cannot be assigned again,
        /// so that value is the one every read of it sees. A local of another type, such as <c>IDisposable</c>, is left
        /// out: <see cref="VisitLocalReference"/> does not follow what the member does with it.</summary>
        /// <param name="operation">The declarator.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitVariableDeclarator(IVariableDeclaratorOperation operation, object? argument)
        {
            if (operation.Symbol.IsUsing
                && TracingSymbols.Is(operation.Symbol.Type, symbols.SpanCapture)
                && operation.Initializer is { } initializer
                && TracingSymbols.SkipConversions(initializer.Value) is IInvocationOperation call
                && Factories.Contains(call.TargetMethod.Name)
                && TracingSymbols.Is(call.TargetMethod.ContainingType, symbols.SpanCapture)
                && !call.TargetMethod.Parameters.Any(parameter => TracingSymbols.Is(parameter.Type, symbols.ActivitySamplingResult)))
            {
                _unscoped[operation.Symbol] = call;
            }

            return null;
        }

        /// <summary>Records a <c>HasSpan</c>, <c>HasNoSpan</c> or <c>HasSpanCount</c> on <c>Assert.That(local)</c>, at
        /// the local.</summary>
        /// <param name="operation">The invocation.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitInvocation(IInvocationOperation operation, object? argument)
        {
            var method = operation.TargetMethod;
            if (WholeCaptureAssertions.Contains(method.Name)
                && TracingSymbols.Is(method.ContainingType, symbols.SpanCaptureAssertions)
                && AssertThatOf(operation) is { } that)
            {
                var value = TracingSymbols.Argument(that, 0).Value;
                if (TracingSymbols.SkipConversions(value) is ILocalReferenceOperation local)
                {
                    _reads[value.Syntax] = local.Local;
                }
            }

            return null;
        }

        /// <summary>Records what a reference to a capture local does with it: a read of the whole capture, a scope or a
        /// use the analyzer cannot follow. A reference inside <see langword="nameof"/> only names the capture.</summary>
        /// <param name="operation">The reference.</param>
        /// <param name="argument">Not used.</param>
        /// <returns><see langword="null"/>.</returns>
        public override object? VisitLocalReference(ILocalReferenceOperation operation, object? argument)
        {
            if (TracingSymbols.Is(operation.Local.Type, symbols.SpanCapture) && !IsInNameOf(operation))
            {
                switch (UseOf(operation))
                {
                    case Use.WholeCaptureRead:
                        _reads[operation.Syntax] = operation.Local;
                        break;
                    case Use.LeftAlone:
                        _leftAlone[operation.Local] = true;
                        break;
                }
            }

            return null;
        }

        /// <summary>Reports each read of a capture that is created unscoped and never scoped or handed on, in source
        /// order, when TUnit may run the member in parallel.</summary>
        /// <param name="context">The context of the member's end.</param>
        /// <param name="parallelism">The parallel constraints of the compilation's tests.</param>
        /// <param name="test">The test method.</param>
        public void Report(OperationBlockAnalysisContext context, TestParallelism parallelism, IMethodSymbol test)
        {
            var reported = _reads
                .Where(pair => _unscoped.ContainsKey(pair.Value) && !_leftAlone.ContainsKey(pair.Value))
                .OrderBy(static pair => pair.Key.SpanStart)
                .ToList();
            if (reported.Count is 0 || !parallelism.MayRunInParallel(test))
            {
                return;
            }

            foreach (var pair in reported)
            {
                IEnumerable<Location> creationLocation = [_unscoped[pair.Value].Syntax.GetLocation()];
                context.ReportDiagnostic(Diagnostic.Create(TracingDiagnostics.UnscopedCapture, pair.Key.GetLocation(), creationLocation, pair.Value.Name));
            }
        }

        /// <summary>Whether an operation is inside the argument of <see langword="nameof"/>, which is never
        /// evaluated.</summary>
        /// <param name="operation">The operation.</param>
        /// <returns>Whether a <see langword="nameof"/> holds it.</returns>
        private static bool IsInNameOf(IOperation operation)
        {
            for (var parent = operation.Parent; parent is not null; parent = parent.Parent)
            {
                if (parent is INameOfOperation)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Classifies a reference to a capture by the operation that uses it, past the conversions around it. A
        /// value whose parent is an invocation or a property reference is its instance: the arguments are wrapped in
        /// argument operations.</summary>
        /// <param name="reference">The reference.</param>
        /// <returns>The use.</returns>
        private Use UseOf(ILocalReferenceOperation reference)
        {
            IOperation value = reference;
            while (value.Parent is IConversionOperation conversion)
            {
                value = conversion;
            }

            return value.Parent switch
            {
                IInvocationOperation call => UseOfMember(call.TargetMethod),
                IPropertyReferenceOperation property => UseOfMember(property.Property),
                IArgumentOperation { Parent: IInvocationOperation call } when TracingSymbols.IsLibraryMethod(call.TargetMethod)
                    => TracingSymbols.Is(call.TargetMethod.ContainingType, symbols.SpanTreeRenderer) ? Use.WholeCaptureRead : Use.Other,
                _ => Use.LeftAlone,
            };
        }

        /// <summary>Classifies a member of the capture that the code uses.</summary>
        /// <param name="member">The method or property.</param>
        /// <returns><see cref="Use.LeftAlone"/> for <c>InCurrentTrace</c>, <see cref="Use.WholeCaptureRead"/> for
        /// <c>Captured</c> and <c>FindByOperationName</c>, <see cref="Use.Other"/> for the rest.</returns>
        private static Use UseOfMember(ISymbol member)
        {
            if (string.Equals(member.Name, "InCurrentTrace", StringComparison.Ordinal))
            {
                return Use.LeftAlone;
            }

            return WholeCaptureMembers.Contains(member.Name) ? Use.WholeCaptureRead : Use.Other;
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
