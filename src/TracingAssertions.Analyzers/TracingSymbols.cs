using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace TracingAssertions.Analyzers;

/// <summary>
/// The types and members the analyzers recognize, resolved once per compilation. A type the compilation does not
/// reference (TUnit, TracingAssertions) is <see langword="null"/>; every comparison with it is then false, so the rules
/// that need it stay silent.
/// </summary>
internal sealed class TracingSymbols
{
    /// <summary>The assembly that declares the assertion entry points TUnit generates for TracingAssertions.</summary>
    private const string AdapterAssembly = "TracingAssertions.TUnit";

    /// <summary>The assembly that declares TUnit's own assertions, <c>IsEqualTo</c> among them.</summary>
    private const string TUnitAssertionsAssembly = "TUnit.Assertions";

    /// <summary>Resolves the symbols of <paramref name="compilation"/>.</summary>
    /// <param name="compilation">The compilation being analyzed.</param>
    private TracingSymbols(Compilation compilation)
    {
        Assert = compilation.GetTypeByMetadataName("TUnit.Assertions.Assert");
        SpanAssertions = AdapterType(compilation, "TUnit.Assertions.Extensions.SpanAssertions");
        SpanCaptureAssertions = AdapterType(compilation, "TUnit.Assertions.Extensions.SpanCaptureAssertions");
        SpanCapture = compilation.GetTypeByMetadataName("TracingAssertions.SpanCapture");
        StatusDescription = Member(compilation.GetTypeByMetadataName("System.Diagnostics.Activity"), "StatusDescription");
        BaseTestAttribute = compilation.GetTypeByMetadataName("TUnit.Core.BaseTestAttribute");
        NotInParallelAttribute = compilation.GetTypeByMetadataName("TUnit.Core.NotInParallelAttribute");
        ParallelGroupAttribute = compilation.GetTypeByMetadataName("TUnit.Core.ParallelGroupAttribute");
        ParallelLimiterAttribute = compilation.GetTypeByMetadataName("TUnit.Core.ParallelLimiterAttribute`1");
    }

    /// <summary>Gets TUnit's <c>Assert</c>.</summary>
    public INamedTypeSymbol? Assert { get; }

    /// <summary>Gets the class TUnit generates for the span assertions of TracingAssertions.TUnit, which declares
    /// <c>HasStatus</c> and <c>HasErrorStatus</c> on <c>Assert.That(span)</c>.</summary>
    public INamedTypeSymbol? SpanAssertions { get; }

    /// <summary>Gets the class TUnit generates for the capture assertions of TracingAssertions.TUnit, which declares
    /// <c>HasSpan</c>, <c>HasNoSpan</c> and <c>HasSpanCount</c> on <c>Assert.That(capture)</c>.</summary>
    public INamedTypeSymbol? SpanCaptureAssertions { get; }

    /// <summary>Gets <c>TracingAssertions.SpanCapture</c>.</summary>
    public INamedTypeSymbol? SpanCapture { get; }

    /// <summary>Gets the property <c>Activity.StatusDescription</c>.</summary>
    public ISymbol? StatusDescription { get; }

    /// <summary>Gets TUnit's <c>BaseTestAttribute</c>, the base of <c>[Test]</c>.</summary>
    public INamedTypeSymbol? BaseTestAttribute { get; }

    /// <summary>Gets TUnit's <c>NotInParallelAttribute</c>.</summary>
    public INamedTypeSymbol? NotInParallelAttribute { get; }

    /// <summary>Gets TUnit's <c>ParallelGroupAttribute</c>.</summary>
    public INamedTypeSymbol? ParallelGroupAttribute { get; }

    /// <summary>Gets TUnit's generic <c>ParallelLimiterAttribute&lt;TParallelLimit&gt;</c>.</summary>
    public INamedTypeSymbol? ParallelLimiterAttribute { get; }

    /// <summary>Resolves the symbols of <paramref name="compilation"/>.</summary>
    /// <param name="compilation">The compilation being analyzed.</param>
    /// <returns>The symbols.</returns>
    public static TracingSymbols Create(Compilation compilation) => new(compilation);

    /// <summary>Gets a type of TracingAssertions.TUnit by its metadata name, also when another assembly of the
    /// compilation declares a type of the same name.</summary>
    /// <param name="compilation">The compilation.</param>
    /// <param name="metadataName">The metadata name of the type.</param>
    /// <returns>The type, or <see langword="null"/> when the compilation does not reference TracingAssertions.TUnit.</returns>
    private static INamedTypeSymbol? AdapterType(Compilation compilation, string metadataName)
        => compilation.GetTypesByMetadataName(metadataName)
            .FirstOrDefault(static type => string.Equals(type.ContainingAssembly.Name, AdapterAssembly, StringComparison.Ordinal));

    /// <summary>Gets the first member of <paramref name="type"/> named <paramref name="name"/>.</summary>
    /// <param name="type">The type, or <see langword="null"/> when the compilation does not reference it.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The member, or <see langword="null"/>.</returns>
    internal static ISymbol? Member(INamedTypeSymbol? type, string name)
        => type?.GetMembers(name).FirstOrDefault();

    /// <summary>Whether two symbols are the same symbol.</summary>
    /// <param name="symbol">The symbol to test.</param>
    /// <param name="expected">The expected symbol; <see langword="null"/> matches nothing.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool Is(ISymbol? symbol, ISymbol? expected) => SymbolEqualityComparer.Default.Equals(symbol, expected);

    /// <summary>Skips the conversions around an operation.</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The first operation that is not a conversion.</returns>
    public static IOperation SkipConversions(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    /// <summary>Gets the receiver of an invocation: the first argument of an extension method, the instance of an
    /// instance method.</summary>
    /// <param name="invocation">The invocation.</param>
    /// <returns>The receiver, or <see langword="null"/> for a static method that is not an extension method.</returns>
    public static IOperation? Receiver(IInvocationOperation invocation)
        => invocation.TargetMethod.IsExtensionMethod ? invocation.Arguments[0].Value : invocation.Instance;

    /// <summary>Gets the argument of <paramref name="invocation"/> for the parameter at <paramref name="ordinal"/>.</summary>
    /// <param name="invocation">The invocation.</param>
    /// <param name="ordinal">The position of the parameter.</param>
    /// <returns>The argument.</returns>
    public static IArgumentOperation Argument(IInvocationOperation invocation, int ordinal)
        => invocation.Arguments.First(argument => Is(argument.Parameter, invocation.TargetMethod.Parameters[ordinal]));

    /// <summary>Whether <paramref name="call"/> is a call of TUnit's <c>Assert.That</c>.</summary>
    /// <param name="call">The invocation.</param>
    /// <returns>Whether it calls <c>Assert.That</c>.</returns>
    public bool IsAssertThat(IInvocationOperation call)
        => string.Equals(call.TargetMethod.Name, "That", StringComparison.Ordinal) && Is(call.TargetMethod.ContainingType, Assert);

    /// <summary>Whether <paramref name="method"/> is declared by TUnit's assertions assembly, as its <c>IsEqualTo</c>
    /// is.</summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether TUnit declares it.</returns>
    public static bool IsTUnitAssertion(IMethodSymbol method)
        => string.Equals(method.ContainingAssembly.Name, TUnitAssertionsAssembly, StringComparison.Ordinal);

    /// <summary>
    /// Whether TUnit may run <paramref name="method"/> in parallel with every other test: it is a test (an attribute
    /// derived from <c>BaseTestAttribute</c>, such as <c>[Test]</c>), and no <c>[NotInParallel]</c>, <c>[ParallelGroup]</c>
    /// or <c>[ParallelLimiter]</c> is on it, or on a class that contains it or a base class of one, as TUnit reads class
    /// attributes from the base classes too. The assembly's attributes are checked once, with
    /// <see cref="LimitsParallelism"/>.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether the method is a test TUnit may run in parallel with the others.</returns>
    public bool MayRunInParallel(IMethodSymbol method)
    {
        var attributes = method.GetAttributes();
        if (!attributes.Any(attribute => DerivesFrom(attribute.AttributeClass, BaseTestAttribute)) || LimitsParallelism(attributes))
        {
            return false;
        }

        for (var container = method.ContainingType; container is not null; container = container.ContainingType)
        {
            for (var type = container; type is not null; type = type.BaseType)
            {
                if (LimitsParallelism(type.GetAttributes()))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>Whether one of <paramref name="attributes"/> takes a test out of the general parallel run:
    /// <c>[NotInParallel]</c> (with constraint keys or without), <c>[ParallelGroup]</c> or <c>[ParallelLimiter]</c>, or an
    /// attribute derived from one of them.</summary>
    /// <param name="attributes">The attributes of a method, a type or the assembly.</param>
    /// <returns>Whether one of them limits the parallelism.</returns>
    public bool LimitsParallelism(ImmutableArray<AttributeData> attributes)
        => attributes.Any(attribute => DerivesFrom(attribute.AttributeClass, NotInParallelAttribute)
            || DerivesFrom(attribute.AttributeClass, ParallelGroupAttribute)
            || DerivesFrom(attribute.AttributeClass, ParallelLimiterAttribute));

    /// <summary>Whether <paramref name="type"/> is <paramref name="baseType"/> or derives from it. A constructed generic
    /// type counts as its definition, so <c>ParallelLimiterAttribute&lt;Limit&gt;</c> is
    /// <c>ParallelLimiterAttribute&lt;TParallelLimit&gt;</c>.</summary>
    /// <param name="type">The type, or <see langword="null"/>.</param>
    /// <param name="baseType">The base type; <see langword="null"/> matches nothing.</param>
    /// <returns>Whether the type is or derives from the base type.</returns>
    private static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol? baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Is(current.OriginalDefinition, baseType))
            {
                return true;
            }
        }

        return false;
    }
}
