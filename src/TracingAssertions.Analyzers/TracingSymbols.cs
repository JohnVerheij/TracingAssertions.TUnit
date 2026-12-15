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

    /// <summary>The assemblies whose methods never scope a capture they are given: TUnit's assertions and the two
    /// assemblies of TracingAssertions. Only the capture's own <c>InCurrentTrace()</c> scopes it.</summary>
    private static readonly ImmutableHashSet<string> LibraryAssemblies =
        ImmutableHashSet.Create(StringComparer.Ordinal, TUnitAssertionsAssembly, "TracingAssertions", AdapterAssembly);

    /// <summary>The compilation, which classifies the conversion from an attribute's class to
    /// <see cref="DataSourceAttribute"/>.</summary>
    private readonly Compilation _compilation;

    /// <summary>Resolves the symbols of <paramref name="compilation"/>.</summary>
    /// <param name="compilation">The compilation being analyzed.</param>
    private TracingSymbols(Compilation compilation)
    {
        _compilation = compilation;
        Assert = compilation.GetTypeByMetadataName("TUnit.Assertions.Assert");
        SpanAssertions = AdapterType(compilation, "TUnit.Assertions.Extensions.SpanAssertions");
        SpanCaptureAssertions = AdapterType(compilation, "TUnit.Assertions.Extensions.SpanCaptureAssertions");
        SpanCapture = compilation.GetTypeByMetadataName("TracingAssertions.SpanCapture");
        SpanTreeRenderer = compilation.GetTypeByMetadataName("TracingAssertions.SpanTreeRenderer");
        ActivitySamplingResult = compilation.GetTypeByMetadataName("System.Diagnostics.ActivitySamplingResult");
        StatusDescription = Member(compilation.GetTypeByMetadataName("System.Diagnostics.Activity"), "StatusDescription");
        BaseTestAttribute = compilation.GetTypeByMetadataName("TUnit.Core.BaseTestAttribute");
        NotInParallelAttribute = compilation.GetTypeByMetadataName("TUnit.Core.NotInParallelAttribute");
        ParallelGroupAttribute = compilation.GetTypeByMetadataName("TUnit.Core.ParallelGroupAttribute");
        RepeatAttribute = compilation.GetTypeByMetadataName("TUnit.Core.RepeatAttribute");
        MatrixDataSourceAttribute = compilation.GetTypeByMetadataName("TUnit.Core.MatrixDataSourceAttribute");
        PairwiseDataSourceAttribute = compilation.GetTypeByMetadataName("TUnit.Core.PairwiseDataSourceAttribute");
        MatrixAttribute = compilation.GetTypeByMetadataName("TUnit.Core.MatrixAttribute");
        TypedMatrixAttribute = compilation.GetTypeByMetadataName("TUnit.Core.MatrixAttribute`1");
        MatrixExclusionAttribute = compilation.GetTypeByMetadataName("TUnit.Core.MatrixExclusionAttribute");
        SkipAttribute = compilation.GetTypeByMetadataName("TUnit.Core.SkipAttribute");
        ExplicitAttribute = compilation.GetTypeByMetadataName("TUnit.Core.ExplicitAttribute");
        InheritsTestsAttribute = compilation.GetTypeByMetadataName("TUnit.Core.InheritsTestsAttribute");
        ArgumentsAttribute = compilation.GetTypeByMetadataName("TUnit.Core.ArgumentsAttribute");
        DataSourceAttribute = compilation.GetTypeByMetadataName("TUnit.Core.IDataSourceAttribute");
        CancellationToken = compilation.GetTypeByMetadataName("System.Threading.CancellationToken");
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

    /// <summary>Gets <c>TracingAssertions.SpanTreeRenderer</c>, whose <c>Render(capture)</c> prints every span of a
    /// capture.</summary>
    public INamedTypeSymbol? SpanTreeRenderer { get; }

    /// <summary>Gets <c>System.Diagnostics.ActivitySamplingResult</c>, which the sampling overloads of
    /// <c>SpanCapture.ForSource</c> and <c>ForSources</c> take.</summary>
    public INamedTypeSymbol? ActivitySamplingResult { get; }

    /// <summary>Gets the property <c>Activity.StatusDescription</c>.</summary>
    public ISymbol? StatusDescription { get; }

    /// <summary>Gets TUnit's <c>BaseTestAttribute</c>, the base of <c>[Test]</c>.</summary>
    public INamedTypeSymbol? BaseTestAttribute { get; }

    /// <summary>Gets TUnit's <c>NotInParallelAttribute</c>.</summary>
    public INamedTypeSymbol? NotInParallelAttribute { get; }

    /// <summary>Gets TUnit's <c>ParallelGroupAttribute</c>, which runs a test only with the tests of its group.</summary>
    public INamedTypeSymbol? ParallelGroupAttribute { get; }

    /// <summary>Gets TUnit's <c>RepeatAttribute</c>: <c>[Repeat(n)]</c> runs a test n + 1 times.</summary>
    public INamedTypeSymbol? RepeatAttribute { get; }

    /// <summary>Gets TUnit's <c>MatrixDataSourceAttribute</c>, which runs a test once per combination of the values of
    /// its parameters.</summary>
    public INamedTypeSymbol? MatrixDataSourceAttribute { get; }

    /// <summary>Gets TUnit's <c>PairwiseDataSourceAttribute</c>, which runs a test for every pair of the values of its
    /// parameters.</summary>
    public INamedTypeSymbol? PairwiseDataSourceAttribute { get; }

    /// <summary>Gets TUnit's <c>MatrixAttribute</c>, which lists the values of a parameter for
    /// <c>[MatrixDataSource]</c>.</summary>
    public INamedTypeSymbol? MatrixAttribute { get; }

    /// <summary>Gets TUnit's <c>MatrixAttribute&lt;T&gt;</c>, which lists them as values of a type.</summary>
    public INamedTypeSymbol? TypedMatrixAttribute { get; }

    /// <summary>Gets TUnit's <c>MatrixExclusionAttribute</c>, which leaves out the combination of a matrix equal to its
    /// values.</summary>
    public INamedTypeSymbol? MatrixExclusionAttribute { get; }

    /// <summary>Gets TUnit's <c>SkipAttribute</c>, which skips a test; a class derived from it can decide at run time not
    /// to.</summary>
    public INamedTypeSymbol? SkipAttribute { get; }

    /// <summary>Gets TUnit's <c>ExplicitAttribute</c>: TUnit runs such a test only when a filter names it alone.</summary>
    public INamedTypeSymbol? ExplicitAttribute { get; }

    /// <summary>Gets TUnit's <c>InheritsTestsAttribute</c>, with which a class runs the tests of its base classes.</summary>
    public INamedTypeSymbol? InheritsTestsAttribute { get; }

    /// <summary>Gets TUnit's <c>ArgumentsAttribute</c>, the data source that gives a test its arguments inline.</summary>
    public INamedTypeSymbol? ArgumentsAttribute { get; }

    /// <summary>Gets TUnit's <c>IDataSourceAttribute</c>, which every data source of a test implements.</summary>
    public INamedTypeSymbol? DataSourceAttribute { get; }

    /// <summary>Gets <c>System.Threading.CancellationToken</c>, which TUnit passes to a test itself.</summary>
    public INamedTypeSymbol? CancellationToken { get; }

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

    /// <summary>Skips the conversions around an operation that call nothing (see <see cref="CallsNothing"/>).</summary>
    /// <param name="operation">The operation.</param>
    /// <returns>The first operation that is not such a conversion.</returns>
    public static IOperation SkipConversions(IOperation operation)
    {
        while (operation is IConversionOperation conversion && CallsNothing(conversion))
        {
            operation = conversion.Operand;
        }

        return operation;
    }

    /// <summary>Whether a conversion calls no code that can do something else: a user-defined one calls its operator, and
    /// one from <see langword="dynamic"/> can call one at run time. An operator that TUnit declares only wraps the value,
    /// as the one to <c>StringValue</c> does for the <see langword="string"/> given to <c>Assert.That</c>.</summary>
    /// <param name="conversion">The conversion.</param>
    /// <returns>Whether it calls nothing, or an operator of TUnit.</returns>
    private static bool CallsNothing(IConversionOperation conversion)
        => conversion.OperatorMethod is { } called ? IsTUnitAssertion(called) : conversion.Operand.Type is not IDynamicTypeSymbol;

    /// <summary>Gets the receiver of an invocation: the argument of the first parameter of an extension method, the
    /// instance of an instance method. The arguments are in the order they are written, so in a static call with named
    /// arguments the receiver need not be the first.</summary>
    /// <param name="invocation">The invocation.</param>
    /// <returns>The receiver, or <see langword="null"/> for a static method that is not an extension method.</returns>
    public static IOperation? Receiver(IInvocationOperation invocation)
        => invocation.TargetMethod.IsExtensionMethod ? Argument(invocation, 0).Value : invocation.Instance;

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

    /// <summary>Whether <paramref name="method"/> is declared by TUnit's assertions or by TracingAssertions, whose
    /// methods read a capture they are given but never scope it.</summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether one of the libraries declares it.</returns>
    public static bool IsLibraryMethod(IMethodSymbol method) => LibraryAssemblies.Contains(method.ContainingAssembly.Name);

    /// <summary>Whether <paramref name="symbol"/> is a TUnit test: it carries an attribute derived from
    /// <c>BaseTestAttribute</c>, such as <c>[Test]</c>.</summary>
    /// <param name="symbol">The method, or another symbol, which is never a test.</param>
    /// <returns>Whether it is a test.</returns>
    public bool IsTest(ISymbol symbol)
        => symbol.GetAttributes().Any(attribute => DerivesFrom(attribute.AttributeClass, BaseTestAttribute));

    /// <summary>Whether one of <paramref name="attributes"/> is TUnit's <c>[NotInParallel]</c> (with constraint keys or
    /// without) or an attribute derived from it.</summary>
    /// <param name="attributes">The attributes of a method, a type or the assembly.</param>
    /// <returns>Whether one of them is <c>[NotInParallel]</c>.</returns>
    public bool HasNotInParallel(ImmutableArray<AttributeData> attributes)
        => attributes.Any(attribute => DerivesFrom(attribute.AttributeClass, NotInParallelAttribute));

    /// <summary>
    /// Whether the data sources of the test that declares <paramref name="parameter"/> always give it a string: the
    /// test has at least one data source, every data source is an <c>[Arguments]</c> (any other one, such as
    /// <c>[MethodDataSource]</c>, cannot be read), and each of them holds a string constant, not
    /// <see langword="null"/>, at the position of the parameter. TUnit gives the values of a row to the parameters by
    /// position; only a trailing array parameter collects the rest, and a string parameter is not one.
    /// </summary>
    /// <param name="parameter">A parameter of a test.</param>
    /// <returns>Whether every row of the test gives it a string that is not <see langword="null"/>.</returns>
    public bool IsAlwaysGivenAString(IParameterSymbol parameter)
    {
        var sources = parameter.ContainingSymbol.GetAttributes().Where(IsDataSource).ToList();
        return sources.Count > 0
            && sources.TrueForAll(source => Is(source.AttributeClass, ArgumentsAttribute) && GivesAString(source, parameter.Ordinal));
    }

    /// <summary>Whether <paramref name="attribute"/> is a data source of a test, such as <c>[Arguments]</c> or
    /// <c>[MethodDataSource]</c>: its class implements TUnit's <c>IDataSourceAttribute</c>.</summary>
    /// <param name="attribute">An attribute of a method or a class.</param>
    /// <returns>Whether it is a data source.</returns>
    public bool IsDataSource(AttributeData attribute) => _compilation.HasImplicitConversion(attribute.AttributeClass, DataSourceAttribute);

    /// <summary>Whether an <c>[Arguments(...)]</c> holds a string constant, not <see langword="null"/>, at
    /// <paramref name="ordinal"/>. Its one constructor parameter is an array (<c>params object?[]?</c>):
    /// <c>[Arguments(null)]</c> passes a <see langword="null"/> array, and code that does not compile holds no array.</summary>
    /// <param name="arguments">The attribute.</param>
    /// <param name="ordinal">The position of the parameter.</param>
    /// <returns>Whether it gives the parameter a string.</returns>
    private static bool GivesAString(AttributeData arguments, int ordinal)
        => arguments.ConstructorArguments.FirstOrDefault() is { Kind: TypedConstantKind.Array, IsNull: false } values
            && ordinal < values.Values.Length
            && values.Values[ordinal].Value is string;

    /// <summary>Whether <paramref name="type"/> is <paramref name="baseType"/> or derives from it. A constructed generic
    /// type counts as its definition.</summary>
    /// <param name="type">The type, or <see langword="null"/>.</param>
    /// <param name="baseType">The base type; <see langword="null"/> matches nothing.</param>
    /// <returns>Whether the type is or derives from the base type.</returns>
    public static bool DerivesFrom(INamedTypeSymbol? type, INamedTypeSymbol? baseType)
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
