using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace TracingAssertions.Analyzers;

/// <summary>
/// Whether TUnit may run a test at the same time as tests that emit on its capture's sources, read from the attributes
/// as TUnit 1.92.1 collects them: those of the test method and of the methods it overrides, of its class and the base
/// classes, and of the assembly. Classes around the test's class do not count: TUnit does not read them. Only
/// <c>[NotInParallel]</c> counts. Bare, it keeps the test from running at the same time as any other test. With
/// constraint keys it does not take the test out of the parallel run; it keeps the test from overlapping with the tests
/// that share a key, and the README advises one key on every test that emits on the source, so those tests do not
/// overlap. A test with <c>[ParallelGroup]</c> or <c>[ParallelLimiter&lt;T&gt;]</c> still runs at the same time as tests
/// without a constraint.
/// </summary>
/// <remarks>The assembly's attributes are checked once per compilation, by the analyzer, before it looks at any
/// method.</remarks>
internal sealed class TestParallelism
{
    /// <summary>The symbols of the compilation.</summary>
    private readonly TracingSymbols _symbols;

    /// <summary>The classes of the compilation that run the tests of their base classes: not abstract, with
    /// <c>[InheritsTests]</c>. Found once, the first time a test of an abstract class needs them.</summary>
    private readonly Lazy<ImmutableArray<INamedTypeSymbol>> _inheritingClasses;

    /// <summary>Reads the parallel constraints of the tests of one compilation.</summary>
    /// <param name="symbols">The symbols of the compilation.</param>
    /// <param name="assembly">The assembly the compilation builds, whose classes may inherit tests.</param>
    public TestParallelism(TracingSymbols symbols, IAssemblySymbol assembly)
    {
        _symbols = symbols;
        _inheritingClasses = new(() => InheritingClasses(assembly), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Whether TUnit may run <paramref name="test"/> at the same time as tests that emit on its sources. It may not when
    /// <c>[NotInParallel]</c> (with constraint keys or without, or an attribute derived from it) is on the method, on a
    /// method it overrides, or on its class or a base class of it. A test of an abstract class runs only as a test of
    /// the classes that inherit it with <c>[InheritsTests]</c>, so it may not either when every such class of the
    /// compilation has <c>[NotInParallel]</c> on itself or a base class. When the compilation has no such class (the
    /// abstract class is in a library of tests), the analyzer cannot see how the test runs and counts it as parallel.
    /// A generic abstract class does not take the attributes of the classes that inherit its tests: TUnit's source
    /// generator reads the constructed base class then, not the derived class.
    /// </summary>
    /// <param name="test">A TUnit test method.</param>
    /// <returns>Whether TUnit may run it in parallel.</returns>
    public bool MayRunInParallel(IMethodSymbol test)
    {
        if (OverridesSerialMethod(test) || IsSerial(test.ContainingType))
        {
            return false;
        }

        return test.ContainingType is not { IsAbstract: true, IsGenericType: false } declaringClass
            || !RunsOnlyInSerialClasses(declaringClass);
    }

    /// <summary>Whether <c>[NotInParallel]</c> is on <paramref name="method"/> or on a method it overrides, as TUnit
    /// reads the attributes of overridden methods too.</summary>
    /// <param name="method">The method.</param>
    /// <returns>Whether one of them carries it.</returns>
    private bool OverridesSerialMethod(IMethodSymbol method)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            if (_symbols.HasNotInParallel(current.GetAttributes()))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <c>[NotInParallel]</c> is on <paramref name="type"/> or on a base class of it, as TUnit reads
    /// the attributes of the base classes too.</summary>
    /// <param name="type">The class.</param>
    /// <returns>Whether one of them carries it.</returns>
    private bool IsSerial(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (_symbols.HasNotInParallel(current.GetAttributes()))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the tests of an abstract class run only in classes TUnit keeps out of the parallel run: at least
    /// one class of the compilation inherits them, and every such class is serial.</summary>
    /// <param name="declaringClass">The abstract class that declares the test.</param>
    /// <returns>Whether every class that runs its tests is serial.</returns>
    private bool RunsOnlyInSerialClasses(INamedTypeSymbol declaringClass)
    {
        var inheriting = _inheritingClasses.Value.Where(type => TracingSymbols.DerivesFrom(type, declaringClass)).ToList();
        return inheriting.Count > 0 && inheriting.TrueForAll(IsSerial);
    }

    /// <summary>Finds the classes of an assembly that run the tests of their base classes, nested classes included.
    /// Walks the namespaces and types with a stack, not recursion, so a deep nesting costs no call stack.</summary>
    /// <param name="assembly">The assembly.</param>
    /// <returns>The classes that are not abstract and carry <c>[InheritsTests]</c>.</returns>
    private ImmutableArray<INamedTypeSymbol> InheritingClasses(IAssemblySymbol assembly)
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
                if (!type.IsAbstract && type.GetAttributes().Any(attribute => TracingSymbols.Is(attribute.AttributeClass, _symbols.InheritsTestsAttribute)))
                {
                    found.Add(type);
                }
            }
        }

        return found.ToImmutable();
    }
}
