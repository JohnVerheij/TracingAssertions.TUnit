using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TracingAssertions.Analyzers;

namespace TracingAssertions.TUnit.Tests.Analyzers;

/// <summary>Tests for <see cref="UnscopedCaptureAnalyzer"/> (<c>TRACEA002</c>, info).</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class UnscopedCaptureAnalyzerTests
{
    /// <summary>The types the snippets use besides the libraries: a parallel limit, an attribute derived from
    /// <c>[NotInParallel]</c>, members named like the capture's that belong to other types, and a helper and a holder a
    /// capture can be handed to.</summary>
    private const string Helpers = """
        public sealed class OneAtATime : TUnit.Core.Interfaces.IParallelLimit
        {
            public int Limit => 1;
        }

        public sealed class SerialAttribute : NotInParallelAttribute
        {
        }

        public sealed class Other
        {
            public static SpanCapture ForSource(string name) => SpanCapture.ForSource(name).InCurrentTrace();
            public Other InCurrentTrace() => this;
        }

        public static class MyExtensions
        {
            public static Task HasSpan(this TUnit.Assertions.Core.IAssertionSource<string> source, string name) => Task.CompletedTask;
            public static TUnit.Assertions.Core.IAssertionSource<SpanCapture> Make(SpanCapture capture) => Assert.That(capture);
        }

        public static class Scoper
        {
            public static void Scope(SpanCapture capture) => capture.InCurrentTrace();
        }

        public sealed class Holder(SpanCapture capture)
        {
            public SpanCapture Capture { get; } = capture;
        }

        """;

    /// <summary>Each whole-capture assertion on an unscoped <see langword="using"/> capture of a test that may run in
    /// parallel is reported at the capture: from <c>ForSource</c> and <c>ForSources</c>, declared with <c>var</c>, with its
    /// type or in a <see langword="using"/> statement, in a lambda and a local function, and once per <c>Assert.That</c>
    /// whatever the chain after it.</summary>
    [Test]
    public Task UnscopedCaptures_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class OrderTests
            {
                private readonly int _orders = 1;

                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                    await Assert.That({|TRACEA002:capture|}).HasNoSpan("order.refund");
                    await Assert.That({|TRACEA002:capture|}).HasSpanCount(_orders);
                }

                [Test]
                public async Task Sources()
                {
                    using SpanCapture capture = SpanCapture.ForSources("Shop.Orders", "Shop.Payments");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place").Because("an order was placed").And.HasNoSpan("order.refund");
                    await Assert.That({|TRACEA002:capture|}).HasSpanWithTag("order.place", "order.id", 42).And.HasSpanCount(2);
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place").Or.HasSpan("order.retry");
                }

                [Test]
                public async Task Statement()
                {
                    using (var capture = SpanCapture.ForSource("Shop.Orders"))
                    {
                        Func<Task> check = async () => await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                        await check();
                        await Local();

                        async Task Local() => await Assert.That({|TRACEA002:capture|}).HasSpanCount(1);
                    }
                }

                public class Nested : Base
                {
                    [Test]
                    public async Task Inside()
                    {
                        using var capture = SpanCapture.ForSource("Shop.Orders");
                        await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                    }
                }

                public class Base
                {
                }
            }
            """], cancellationToken);

    /// <summary><c>Captured</c>, <c>FindByOperationName(...)</c> and <c>SpanTreeRenderer.Render(capture)</c> read the
    /// whole capture as <c>HasSpan</c> and <c>HasSpanCount</c> do, and are reported at the capture. Reads of a part of it
    /// (<c>FindByOperationNameAndTag</c>, <c>ChildrenOf</c>), other members, and calls of TUnit's and TracingAssertions'
    /// methods that take the capture neither are reported nor leave the capture alone.</summary>
    [Test]
    public Task WholeCaptureReads_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Reads(Activity span)
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}.Captured.Count).IsEqualTo(2);
                    var place = {|TRACEA002:capture|}.FindByOperationName("order.place");
                    var tree = SpanTreeRenderer.Render({|TRACEA002:capture|});
                    var tagged = SpanTreeRenderer.Render({|TRACEA002:capture|}, new SpanTreeOptions { TagKeys = ["order.id"] });
                    foreach (var captured in {|TRACEA002:capture|}.Captured)
                    {
                        Console.WriteLine(captured.DisplayName);
                    }

                    var byTag = capture.FindByOperationNameAndTag("order.place", "order.id", 42);
                    var children = capture.ChildrenOf(span);
                    var hash = capture.GetHashCode();
                    await Assert.That(span).HasChildSpanCount(capture, 1);
                    await Assert.That(capture).IsNotNull();
                    await Assert.That((object)capture).IsNotNull();
                    Console.WriteLine($"{place} {tree} {tagged} {byTag} {children.Count} {hash}");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a capture scoped where it is created or later in the member, a capture whose creation is not
    /// seen (a helper's result, a copy, a field, a parameter, a local that is not <see langword="using"/>, another type's
    /// <c>ForSource</c>), and assertions that do not read the whole capture or do not start at <c>Assert.That</c>.</summary>
    [Test]
    public Task ScopedOrUnknownCaptures_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class OrderTests
            {
                private readonly SpanCapture _capture = SpanCapture.ForSource("Shop.Orders");

                [Test]
                public async Task Scoped()
                {
                    using var created = SpanCapture.ForSource("Shop.Orders").InCurrentTrace();
                    await Assert.That(created).HasSpan("order.place");
                    using var later = SpanCapture.ForSource("Shop.Orders");
                    later.InCurrentTrace();
                    await Assert.That(later).HasSpanCount(1);
                    using var chained = SpanCapture.ForSources("Shop.Orders").InCurrentTrace();
                    await Assert.That(chained).HasNoSpan("order.refund");
                }

                [Test]
                public async Task Unknown(SpanCapture parameter)
                {
                    using var helper = NewCapture();
                    await Assert.That(helper).HasSpan("order.place");
                    using var copy = parameter;
                    await Assert.That(copy).HasSpan("order.place");
                    await Assert.That(_capture).HasSpan("order.place");
                    await Assert.That(parameter).HasSpan("order.place");
                    var notDisposed = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(notDisposed).HasSpan("order.place");
                    using var other = Other.ForSource("Shop.Orders");
                    await Assert.That(other).HasSpan("order.place");
                    new Other().InCurrentTrace();
                    await Assert.That(SpanCapture.ForSource("Shop.Orders")).HasSpanCount(0);
                }

                [Test]
                public async Task OtherAssertions(Activity span)
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpanWithTag("order.place", "order.id", 42);
                    await Assert.That(span).HasChildSpanCount(capture, 1);
                    await Assert.That(capture).IsNotNull();
                    var source = Assert.That(capture);
                    await source.HasSpan("order.place");
                    await Assert.That("text").HasSpan("order.place");
                }

                private static SpanCapture NewCapture() => SpanCapture.ForSource("Shop.Orders").InCurrentTrace();
            }
            """], cancellationToken);

    /// <summary>Left alone: a capture the test scopes with <c>capture?.InCurrentTrace()</c> or could scope elsewhere,
    /// because it passes the capture to its own method or a constructor, copies it to another variable (also through a
    /// conversion), or takes <c>InCurrentTrace</c> as a delegate.</summary>
    [Test]
    public Task CapturesScopedOrHandedOn_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class OrderTests
            {
                [Test]
                public async Task Conditional()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    capture?.InCurrentTrace();
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test]
                public async Task Helper()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    Scoper.Scope(capture);
                    await Assert.That(capture).HasSpanCount(1);
                    await MyExtensions.Make(capture).HasSpan("order.place");
                }

                [Test]
                public async Task Copied()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    var copy = capture;
                    copy.InCurrentTrace();
                    await Assert.That(capture).HasNoSpan("order.refund");
                }

                [Test]
                public async Task Converted()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    IDisposable disposable = capture;
                    Console.WriteLine(disposable);
                    await Assert.That(capture).HasSpanCount(1);
                }

                [Test]
                public async Task Constructed()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    var holder = new Holder(capture);
                    holder.Capture.InCurrentTrace();
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test]
                public async Task MethodGroup()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    Func<SpanCapture> scope = capture.InCurrentTrace;
                    scope();
                    await Assert.That(capture).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a capture created with a sampling overload, <c>ForSource(name, sampling)</c> or
    /// <c>ForSources(sampling, names)</c>, which marks a test that works outside the test's trace on purpose (the repo's
    /// own <c>SamplingPropagationData_CapturesTheSpanWithoutRecordedData</c> starts its span under a new
    /// root).</summary>
    [Test]
    public Task CapturesWithASamplingResult_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Sampled()
                {
                    using var one = SpanCapture.ForSource("Shop.Orders", ActivitySamplingResult.PropagationData);
                    using var both = SpanCapture.ForSources(ActivitySamplingResult.AllData, "Shop.Orders", "Shop.Payments");
                    await Assert.That(one).HasSpan("order.place");
                    await Assert.That(both.Captured).Count().IsEqualTo(2);
                    Console.WriteLine(SpanTreeRenderer.Render(both));
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a method that is not a test, and a test with <c>[NotInParallel]</c> (bare, with a key, or
    /// derived) on the method or on the method it overrides, which TUnit reads too.</summary>
    [Test]
    public Task MethodsOutOfTheParallelRun_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Methods
            {
                public async Task Helper()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, NotInParallel]
                public async Task Serial()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, NotInParallel("Shop.Orders")]
                public async Task Keyed()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, Serial]
                public async Task Derived()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            public class SerialBase
            {
                [Test, NotInParallel]
                public virtual Task Overridden() => Task.CompletedTask;
            }

            public class Middle : SerialBase
            {
                public override Task Overridden() => Task.CompletedTask;
            }

            public class Override : Middle
            {
                [Test]
                public override async Task Overridden()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a test whose class or a base class of it carries <c>[NotInParallel]</c>, bare or with a key.
    /// TUnit reads the attributes of the base classes too.</summary>
    [Test]
    public Task ClassesOutOfTheParallelRun_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            [NotInParallel("Shop.Orders")]
            public class KeyedClass
            {
                [Test]
                public async Task Keyed()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            [NotInParallel]
            public abstract class SerialBase
            {
            }

            public class Derived : SerialBase
            {
                [Test]
                public async Task Inherited()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>Reported: <c>[ParallelGroup]</c> and <c>[ParallelLimiter&lt;T&gt;]</c> on the method, its class or a base
    /// class. On TUnit 1.92.1 such a test ran at the same time as a test without a constraint.</summary>
    [Test]
    public Task GroupsAndLimiters_AreReported(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Methods
            {
                [Test, ParallelGroup("orders")]
                public async Task Grouped()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }

                [Test, ParallelLimiter<OneAtATime>]
                public async Task Limited()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }

            [ParallelGroup("orders")]
            public class GroupedClass
            {
                [Test]
                public async Task Grouped()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }

            [ParallelLimiter<OneAtATime>]
            public abstract class LimitedBase
            {
            }

            public class LimitedDerived : LimitedBase
            {
                [Test]
                public async Task Limited()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>Reported: a <c>[NotInParallel]</c> on a class around the test's class, which TUnit does not read (on TUnit
    /// 1.92.1 such a test ran at the same time as a test without a constraint), and an override of a test that has no
    /// constraint.</summary>
    [Test]
    public Task EnclosingClassesAndPlainOverrides_AreReported(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            [NotInParallel]
            public class Outer
            {
                public class Inner
                {
                    [Test]
                    public async Task Nested()
                    {
                        using var capture = SpanCapture.ForSource("Shop.Orders");
                        await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                    }
                }
            }

            public class PlainBase
            {
                [Test]
                public virtual Task Overridden() => Task.CompletedTask;
            }

            public class PlainOverride : PlainBase
            {
                [Test]
                public override async Task Overridden()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a test of an abstract class whose tests run only in serial classes. Every class of the
    /// project that inherits them with <c>[InheritsTests]</c> carries <c>[NotInParallel]</c> on itself or on a base
    /// class, also in a namespace or nested in a class; an abstract class and a class without <c>[InheritsTests]</c> do
    /// not run the tests and do not count.</summary>
    [Test]
    public Task InheritedTests_RunOnlyInSerialClasses_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public abstract class OrderTestsBase
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            [InheritsTests, NotInParallel]
            public class SqlOrderTests : OrderTestsBase
            {
            }

            [NotInParallel("Shop.Orders")]
            public abstract class SerialMiddle : OrderTestsBase
            {
            }

            [InheritsTests]
            public abstract class AbstractOrderTests : OrderTestsBase
            {
            }

            public class PlainDerived : OrderTestsBase
            {
            }

            public class Suites
            {
                [InheritsTests, Serial]
                public class NestedOrderTests : OrderTestsBase
                {
                }
            }

            namespace Shop.Tests
            {
                [InheritsTests]
                public class MemoryOrderTests : SerialMiddle
                {
                }
            }
            """], cancellationToken);

    /// <summary>Reported: a test of an abstract class that no class of the project inherits (the analyzer cannot see how
    /// it runs), one that a class without <c>[NotInParallel]</c> inherits besides a serial one, and one of a generic
    /// abstract class, whose tests TUnit's source generator runs with the attributes of the constructed base class, not
    /// of the class that inherits them.</summary>
    [Test]
    public Task InheritedTests_ThatMayRunInParallel_AreReported(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public abstract class NotInheritedBase
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }

            public abstract class MixedBase
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }

            [InheritsTests, NotInParallel]
            public class SerialMixed : MixedBase
            {
            }

            [InheritsTests]
            public class ParallelMixed : MixedBase
            {
            }

            public abstract class GenericBase<T>
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }

            [InheritsTests, NotInParallel]
            public class SerialGeneric : GenericBase<int>
            {
            }
            """], cancellationToken);

    /// <summary><c>[assembly: NotInParallel]</c> takes every test of the project out of the parallel run.</summary>
    [Test]
    public Task NotInParallelOnTheAssembly_LeavesEveryTestAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            [assembly: NotInParallel]

            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>The message names the capture, and the additional location is the call that creates it.</summary>
    [Test]
    public async Task Diagnostic_NamesTheCapture_AndPointsAtItsCreation(CancellationToken cancellationToken)
    {
        var source = AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var orders = (SpanCapture.ForSource("Shop.Orders"));
                    await Assert.That(orders).HasSpanCount(2);
                }
            }
            """;

        var diagnostic = (await AnalyzerHarness.DiagnosticsAsync(new UnscopedCaptureAnalyzer(), source, cancellationToken)).Single();
        var text = diagnostic.Location.SourceTree!.ToString();
        var creation = diagnostic.AdditionalLocations.Single().SourceSpan;

        using (Assert.Multiple())
        {
            await Assert.That(diagnostic.GetMessage(CultureInfo.InvariantCulture)).IsEqualTo(
                "The capture 'orders' is not scoped to the test's trace, so this read of the whole capture also sees the spans that tests running in parallel emit on its sources: create it with InCurrentTrace()");
            await Assert.That(text.Substring(creation.Start, creation.Length)).IsEqualTo("SpanCapture.ForSource(\"Shop.Orders\")");
        }
    }

    /// <summary>Code that does not compile, such as a <see langword="using"/> local without a value, is analyzed without
    /// an exception and without a diagnostic.</summary>
    [Test]
    public async Task CodeThatDoesNotCompile_IsLeftAlone(CancellationToken cancellationToken)
    {
        var (errors, diagnostics, exceptions) = await AnalyzerHarness.AnalyzeAsync(new UnscopedCaptureAnalyzer(), AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using SpanCapture capture;
                    await Assert.That(capture).HasSpan("order.place");
                }
            }
            """, cancellationToken);

        using (Assert.Multiple())
        {
            await Assert.That(errors).IsNotEmpty();
            await Assert.That(diagnostics).IsEmpty();
            await Assert.That(exceptions).IsEmpty();
        }
    }

    /// <summary>A project that references neither TUnit nor TracingAssertions gets nothing.</summary>
    [Test]
    public Task WithoutTheLibraries_NothingIsReported(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(
            new UnscopedCaptureAnalyzer(),
            ["""
            public class OrderTests
            {
                public void Places() { using var stream = new System.IO.MemoryStream(); }
            }
            """],
            AnalyzerHarness.WithoutTestLibraries,
            cancellationToken);

    /// <summary>A type of another assembly named like the generated <c>SpanCaptureAssertions</c> does not hide
    /// TracingAssertions' own.</summary>
    [Test]
    public Task AnotherSpanCaptureAssertionsType_DoesNotHideTheRule(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            namespace TUnit.Assertions.Extensions
            {
                public static class SpanCaptureAssertions
                {
                }
            }

            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>Many assertions on one capture are each reported once, in source order.</summary>
    [Test]
    public async Task ManyAssertions_AreReportedInSourceOrder(CancellationToken cancellationToken)
    {
        var assertions = string.Concat(Enumerable.Range(0, 50).Select(static index => string.Create(
            CultureInfo.InvariantCulture,
            $"        await Assert.That(capture).HasSpanCount({index});\n")));
        var source = AnalyzerHarness.Usings + "public class OrderTests\n{\n    [Test]\n    public async Task Places()\n    {\n"
            + "        using var capture = SpanCapture.ForSource(\"Shop.Orders\");\n" + assertions + "    }\n}\n";

        var diagnostics = await AnalyzerHarness.DiagnosticsAsync(new UnscopedCaptureAnalyzer(), source, cancellationToken);
        var starts = diagnostics.Select(static diagnostic => diagnostic.Location.SourceSpan.Start).ToList();

        using (Assert.Multiple())
        {
            await Assert.That(starts).Count().IsEqualTo(50);
            await Assert.That(starts).IsInOrder();
        }
    }
}
