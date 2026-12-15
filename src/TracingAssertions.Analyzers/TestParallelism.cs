using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace TracingAssertions.Analyzers;

/// <summary>
/// Whether TUnit may run a test at the same time as tests that emit on its capture's sources, read from the attributes
/// as TUnit 1.92.1 collects them: those of the test method and of the methods it overrides, of the class that runs it
/// and its base classes, and of the assembly. Classes around the test's class do not count: TUnit does not read them.
/// <c>[NotInParallel]</c>, bare, keeps the test from running at the same time as any other test. With constraint keys
/// it does not take the test out of the parallel run; it keeps the test from overlapping with the tests that share a
/// key, and the README advises one key on every test that emits on the source, so those tests do not overlap.
/// <c>[ParallelGroup]</c> runs the test after the tests without a constraint and the keyed ones, one group after
/// another, so the test overlaps only the other runs of its group. Its group is the nearest <c>[ParallelGroup]</c>, the
/// method's before the class's, the class's before a base class's, the assembly's last; the tests of the group that
/// also have <c>[NotInParallel]</c> run after every plain group. Alone in its group and run once, the test overlaps no
/// test. A test with <c>[ParallelLimiter&lt;T&gt;]</c> still runs at the same time as tests without a constraint.
/// </summary>
/// <remarks>The assembly's <c>[NotInParallel]</c> is checked once per compilation, by the analyzer, before it looks at
/// any method.</remarks>
internal sealed class TestParallelism
{
    /// <summary>The symbols of the compilation.</summary>
    private readonly TracingSymbols _symbols;

    /// <summary>The assembly the compilation builds, whose attributes apply to every test.</summary>
    private readonly IAssemblySymbol _assembly;

    /// <summary>The classes of the compilation that can run tests: those that are not abstract, nested classes included.
    /// Found once, the first time a test needs them.</summary>
    private readonly Lazy<ImmutableArray<INamedTypeSymbol>> _runningClasses;

    /// <summary>The running classes that also run the tests of their base classes: those with
    /// <c>[InheritsTests]</c>.</summary>
    private readonly Lazy<ImmutableArray<INamedTypeSymbol>> _inheritingClasses;

    /// <summary>How many runs of the compilation's tests each <c>[ParallelGroup]</c> key holds as the nearest group of
    /// a test without <c>[NotInParallel]</c>, a test that runs more than once counted twice, and whether a test is in a
    /// group that is not known, which can be any of them. Counted once, the first time a test with a group needs
    /// it.</summary>
    private readonly Lazy<(ImmutableDictionary<string, int> Runs, bool AnyUnknown)> _groupRuns;

    /// <summary>Counts the rows of the matrices.</summary>
    private readonly MatrixRows _matrix;

    /// <summary>Reads the parallel constraints of the tests of one compilation.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="assembly">The assembly the compilation builds, whose classes run the tests.</param>
    public TestParallelism(TracingSymbols symbols, IAssemblySymbol assembly)
    {
        _symbols = symbols;
        _assembly = assembly;
        _matrix = new(symbols);
        _runningClasses = new(() => RunningClasses(assembly), LazyThreadSafetyMode.ExecutionAndPublication);
        _inheritingClasses = new(() => [.. _runningClasses.Value.Where(InheritsTests)], LazyThreadSafetyMode.ExecutionAndPublication);
        _groupRuns = new(CountGroupRuns, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Whether TUnit may run <paramref name="test"/> at the same time as tests that emit on its sources. It may not when
    /// <c>[NotInParallel]</c> (with constraint keys or without, or an attribute derived from it) is on the method, on a
    /// method it overrides, or on its class or a base class of it, or when <c>[Skip]</c> (not a class derived from it,
    /// which can decide at run time not to skip) or <c>[Explicit]</c> is on one of those or on the assembly: it then
    /// does not run with ordinary tests (see <see cref="IsNotRun"/>). Otherwise
    /// it may not when every class that runs it keeps it apart: the class itself unless it is abstract, and the classes
    /// of the compilation that inherit its tests with <c>[InheritsTests]</c> and do not override it, under whose
    /// attributes TUnit runs them, also those of a generic class. A class keeps it apart with <c>[NotInParallel]</c> on
    /// itself or a base class, with <c>[Skip]</c> or <c>[Explicit]</c>, or when the test's nearest <c>[ParallelGroup]</c>
    /// holds no other run of
    /// the compilation's tests and the test runs once (see <see cref="RunsAloneInItsGroup"/>). A test of an abstract class
    /// that every inheriting class overrides never runs. A test of an abstract class that no class of the compilation
    /// inherits (the class is in a library of tests) may run in parallel: the analyzer cannot see how it runs.
    /// </summary>
    /// <param name="test">A TUnit test method.</param>
    /// <returns>Whether TUnit may run it in parallel.</returns>
    public bool MayRunInParallel(IMethodSymbol test)
    {
        if (OverridesSerialMethod(test) || IsSerial(test.ContainingType) || IsNotRun(ScopeAttributes(test, test.ContainingType)))
        {
            return false;
        }

        var heirs = Heirs(test.ContainingType);
        var runners = Runners(test, heirs);
        return runners.Count is 0 ? heirs.Count is 0 : !runners.TrueForAll(runner => KeepsApart(test, runner));
    }

    /// <summary>Gets <paramref name="method"/> and the methods it overrides, nearest first.</summary>
    /// <param name="method">The method.</param>
    /// <returns>The method and its overridden methods.</returns>
    private static List<IMethodSymbol> MethodAndOverridden(IMethodSymbol method)
    {
        var chain = new List<IMethodSymbol>();
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            chain.Add(current);
        }

        return chain;
    }

    /// <summary>Gets <paramref name="type"/> and its base classes, nearest first.</summary>
    /// <param name="type">The class.</param>
    /// <returns>The class and its base classes.</returns>
    private static List<INamedTypeSymbol> ClassAndBases(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var current = type; current is not null; current = current.BaseType)
        {
            chain.Add(current);
        }

        return chain;
    }

    /// <summary>Finds the classes of an assembly that can run tests: those that are not abstract, nested classes
    /// included. Walks the namespaces and types with a stack, not recursion, so a deep nesting costs no call
    /// stack.</summary>
    /// <param name="assembly">The assembly.</param>
    /// <returns>The classes that are not abstract.</returns>
    private static ImmutableArray<INamedTypeSymbol> RunningClasses(IAssemblySymbol assembly)
    {
        var found = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
        var pending = new Stack<INamespaceOrTypeSymbol>();
        pending.Push(assembly.GlobalNamespace);
        while (pending.Count > 0)
        {
            var container = pending.Pop();
            if (container is INamespaceSymbol space)
            {
                foreach (var child in space.GetNamespaceMembers())
                {
                    pending.Push(child);
                }
            }

            foreach (var type in container.GetTypeMembers())
            {
                pending.Push(type);
                if (!type.IsAbstract)
                {
                    found.Add(type);
                }
            }
        }

        return found.ToImmutable();
    }

    /// <summary>Whether <c>[NotInParallel]</c> is on <paramref name="method"/> or on a method it overrides, as TUnit
    /// reads the attributes of overridden methods too.</summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether one of them carries it.</returns>
    private bool OverridesSerialMethod(IMethodSymbol method)
        => MethodAndOverridden(method).Exists(current => _symbols.HasNotInParallel(current.GetAttributes()));

    /// <summary>Whether <c>[NotInParallel]</c> is on <paramref name="type"/> or on a base class of it, as TUnit reads
    /// the attributes of the base classes too.</summary>
    /// <param name="type">The class.</param>
    /// <returns>Whether one of them carries it.</returns>
    private bool IsSerial(INamedTypeSymbol type)
        => ClassAndBases(type).Exists(current => _symbols.HasNotInParallel(current.GetAttributes()));

    /// <summary>Whether a class runs the tests of its base classes: it carries <c>[InheritsTests]</c>.</summary>
    /// <param name="type">The class.</param>
    /// <returns>Whether it inherits tests.</returns>
    private bool InheritsTests(INamedTypeSymbol type)
        => type.GetAttributes().Any(attribute => TracingSymbols.Is(attribute.AttributeClass, _symbols.InheritsTestsAttribute));

    /// <summary>Gets the methods of <paramref name="runner"/> and of the classes between it and the class of
    /// <paramref name="test"/> that override the test. TUnit 1.92.1 does not run the test in a class with such an
    /// override: an override with <c>[Test]</c> is a test of the class, one without it is no test at all.</summary>
    /// <param name="runner">A class that derives from the test's class.</param>
    /// <param name="test">A test method.</param>
    /// <returns>The overriding methods.</returns>
    private static IEnumerable<IMethodSymbol> Overriders(INamedTypeSymbol runner, IMethodSymbol test)
        => ClassAndBases(runner)
            .TakeWhile(type => !TracingSymbols.Is(type.OriginalDefinition, test.ContainingType.OriginalDefinition))
            .SelectMany(type => type.GetMembers(test.Name))
            .OfType<IMethodSymbol>()
            .Where(method => MethodAndOverridden(method).Skip(1).Any(overridden => TracingSymbols.Is(overridden.OriginalDefinition, test.OriginalDefinition)));

    /// <summary>Whether one of <paramref name="attributes"/> is <c>[Skip]</c> itself or <c>[Explicit]</c>. TUnit never
    /// runs a skipped test; it runs explicit tests only when the filter matches explicit tests and no others, so they
    /// never overlap an ordinary test. Explicit tests that one filter matches, or the rows of one, can overlap each other:
    /// the rule leaves that out, as such a run is started by hand. A class derived from <c>[Skip]</c> can decide at run time not to skip, so it does not
    /// count.</summary>
    /// <param name="attributes">The attributes TUnit reads for a run of a test.</param>
    /// <returns>Whether the run overlaps no ordinary test.</returns>
    private bool IsNotRun(IEnumerable<AttributeData> attributes)
        => attributes.Any(attribute => TracingSymbols.Is(attribute.AttributeClass, _symbols.SkipAttribute)
            || TracingSymbols.Is(attribute.AttributeClass, _symbols.ExplicitAttribute));

    /// <summary>Gets the classes of the compilation that inherit the tests of <paramref name="declaringClass"/> with
    /// <c>[InheritsTests]</c>.</summary>
    /// <param name="declaringClass">The class that declares a test.</param>
    /// <returns>The inheriting classes.</returns>
    private List<INamedTypeSymbol> Heirs(INamedTypeSymbol declaringClass)
        => [.. _inheritingClasses.Value.Where(type => TracingSymbols.DerivesFrom(type, declaringClass))];

    /// <summary>Gets the classes that run <paramref name="test"/>: its class unless it is abstract, and the inheriting
    /// classes that do not override it.</summary>
    /// <param name="test">The test method.</param>
    /// <param name="heirs">The classes that inherit the tests of its class.</param>
    /// <returns>The classes that run it, each once.</returns>
    private static List<INamedTypeSymbol> Runners(IMethodSymbol test, List<INamedTypeSymbol> heirs)
    {
        IEnumerable<INamedTypeSymbol> itself = test.ContainingType.IsAbstract ? [] : [test.ContainingType];
        return [.. itself
            .Concat(heirs.Where(heir => !Overriders(heir, test).Any()))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)];
    }

    /// <summary>Whether a class that runs <paramref name="test"/> keeps it apart from the tests that run at the same time:
    /// it has <c>[NotInParallel]</c> on itself or a base class, the run is skipped or explicit, or the test runs alone in
    /// its group.</summary>
    /// <param name="test">The test method.</param>
    /// <param name="runner">A class that runs it.</param>
    /// <returns>Whether the run is kept apart.</returns>
    private bool KeepsApart(IMethodSymbol test, INamedTypeSymbol runner)
        => IsSerial(runner) || IsNotRun(ScopeAttributes(test, runner)) || RunsAloneInItsGroup(test, runner);

    /// <summary>Gets the tests a class runs: its own, and with <c>[InheritsTests]</c> those of its base classes, less
    /// those that a method of the class or of a class between overrides. TUnit 1.92.1 runs such a base test in that
    /// class neither as itself nor through the override: an override with <c>[Test]</c> is a test of the class, one
    /// without it is no test at all.</summary>
    /// <param name="runner">A class that is not abstract.</param>
    /// <returns>The test methods it runs.</returns>
    private IEnumerable<IMethodSymbol> TestsRunBy(INamedTypeSymbol runner)
    {
        IEnumerable<INamedTypeSymbol> declaring = InheritsTests(runner) ? ClassAndBases(runner) : [runner];
        return declaring.SelectMany(static type => type.GetMembers()).OfType<IMethodSymbol>()
            .Where(test => _symbols.IsTest(test) && !Overriders(runner, test).Any());
    }

    /// <summary>Gets the attributes TUnit reads for a run of <paramref name="test"/> by <paramref name="runner"/>: those
    /// of the test and the methods it overrides, of the class and its base classes, and of the assembly.</summary>
    /// <param name="test">The test method.</param>
    /// <param name="runner">The class that runs it.</param>
    /// <returns>The attributes.</returns>
    private IEnumerable<AttributeData> ScopeAttributes(IMethodSymbol test, INamedTypeSymbol runner)
        => MethodAndOverridden(test).SelectMany(static method => method.GetAttributes())
            .Concat(ClassAndBases(runner).SelectMany(static type => type.GetAttributes()))
            .Concat(_assembly.GetAttributes());

    /// <summary>Gets the group of a run of a test: the key of the nearest <c>[ParallelGroup]</c> in the order of
    /// <see cref="ScopeAttributes"/>, the one TUnit takes. An attribute derived from it can give its base class any key,
    /// so its group is not known.</summary>
    /// <param name="test">The test method.</param>
    /// <param name="runner">The class that runs it.</param>
    /// <returns>The group key, <see langword="null"/> for a group that is not known, and none when the test is in no
    /// group.</returns>
    private IEnumerable<string?> Group(IMethodSymbol test, INamedTypeSymbol runner)
        => ScopeAttributes(test, runner)
            .Where(attribute => TracingSymbols.DerivesFrom(attribute.AttributeClass, _symbols.ParallelGroupAttribute))
            .Take(1)
            .Select(attribute => TracingSymbols.Is(attribute.AttributeClass, _symbols.ParallelGroupAttribute)
                ? attribute.ConstructorArguments.FirstOrDefault().Value as string
                : null);

    /// <summary>Whether TUnit runs a test more than once in a class, so that its runs overlap within its group: the
    /// nearest <c>[Repeat(n)]</c> with n above 0 (n + 1 runs), more than one data source on the method or on the class
    /// (each gives at least one row), or a matrix with more than one row on the method, or on the class for one of its
    /// constructors (see <see cref="MatrixRows"/>). A single other data source counts as one run, whatever rows it gives:
    /// the analyzer cannot count the rows of a <c>[MethodDataSource]</c>.</summary>
    /// <param name="test">The test method.</param>
    /// <param name="runner">The class that runs it.</param>
    /// <returns>Whether it runs more than once.</returns>
    private bool RunsMoreThanOnce(IMethodSymbol test, INamedTypeSymbol runner)
    {
        var ofClass = runner.GetAttributes();
        return ScopeAttributes(test, runner).Where(attribute => TracingSymbols.Is(attribute.AttributeClass, _symbols.RepeatAttribute))
                .Take(1).Select(static repeat => repeat.ConstructorArguments.FirstOrDefault().Value).OfType<int>().Any(static times => times > 0)
            || test.GetAttributes().Where(_symbols.IsDataSource).Skip(1).Any()
            || ofClass.Where(_symbols.IsDataSource).Skip(1).Any()
            || _matrix.AreSeveral(test.GetAttributes(), test.Parameters)
            || runner.InstanceConstructors.Any(constructor => _matrix.AreSeveral(ofClass, constructor.Parameters));
    }

    /// <summary>Counts the runs of the compilation's tests per <c>[ParallelGroup]</c> key: every test of every class
    /// that runs tests (see <see cref="TestsRunBy"/>), under its group, once, or twice when it runs more than once. A test
    /// with <c>[NotInParallel]</c> on itself, a method it overrides, the class or a base class is left out: TUnit 1.92.1
    /// runs a test of a group that also has <c>[NotInParallel]</c> after every plain group, so it overlaps none of their
    /// tests. A skipped or <c>[Explicit]</c> test is left out too, as it does not run with ordinary tests (see
    /// <see cref="IsNotRun"/>).</summary>
    /// <returns>The number of runs per known group key, and whether a test is in a group that is not known.</returns>
    private (ImmutableDictionary<string, int> Runs, bool AnyUnknown) CountGroupRuns()
    {
        var runs = _runningClasses.Value
            .Where(runner => !IsSerial(runner))
            .SelectMany(runner => TestsRunBy(runner)
                .Where(test => !OverridesSerialMethod(test) && !IsNotRun(ScopeAttributes(test, runner)))
                .SelectMany(test => Group(test, runner).Select(key => (Key: key, Runs: RunsMoreThanOnce(test, runner) ? 2 : 1))))
            .ToLookup(static run => run.Key, static run => run.Runs, StringComparer.Ordinal);
        return (
            runs.Where(static group => group.Key is not null)
                .ToImmutableDictionary(static group => group.Key!, static group => group.Sum(), StringComparer.Ordinal),
            runs.Contains(null));
    }

    /// <summary>Whether the run of <paramref name="test"/> by <paramref name="runner"/> overlaps no other run: its group,
    /// the nearest <c>[ParallelGroup]</c>, holds no other run of the compilation's tests (see
    /// <see cref="CountGroupRuns"/>), and the test runs once. No test is known to be alone when its group is not known, or
    /// while the group of another test is not. TUnit runs the groups one after another, after the tests without a
    /// constraint and the keyed ones.</summary>
    /// <param name="test">The test method.</param>
    /// <param name="runner">The class that runs it.</param>
    /// <returns>Whether it runs alone in its group.</returns>
    private bool RunsAloneInItsGroup(IMethodSymbol test, INamedTypeSymbol runner)
        => Group(test, runner).Any(key => key is not null && !_groupRuns.Value.AnyUnknown && _groupRuns.Value.Runs.GetValueOrDefault(key) < 2);
}
