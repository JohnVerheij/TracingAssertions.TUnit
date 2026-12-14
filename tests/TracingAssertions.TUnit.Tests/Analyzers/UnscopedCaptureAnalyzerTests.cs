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
    /// <c>[NotInParallel]</c>, and members named like the capture's that belong to other types.</summary>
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
                    await Assert.That(capture.Captured.Count).IsEqualTo(1);
                    await Assert.That(span).HasChildSpanCount(capture, 1);
                    await Assert.That(capture).IsNotNull();
                    var source = Assert.That(capture);
                    await source.HasSpan("order.place");
                    await MyExtensions.Make(capture).HasSpan("order.place");
                    await Assert.That("text").HasSpan("order.place");
                }

                private static SpanCapture NewCapture() => SpanCapture.ForSource("Shop.Orders").InCurrentTrace();
            }
            """], cancellationToken);

    /// <summary>Left alone: a method that is not a test, and a test that <c>[NotInParallel]</c> (with or without keys, or
    /// derived), <c>[ParallelGroup]</c> or <c>[ParallelLimiter]</c> on the method takes out of the general parallel
    /// run.</summary>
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

                [Test, ParallelGroup("orders")]
                public async Task Grouped()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, ParallelLimiter<OneAtATime>]
                public async Task Limited()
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
            """], cancellationToken);

    /// <summary>Left alone: a test whose class, a class around it or a base class of one carries <c>[NotInParallel]</c>
    /// (with keys), <c>[ParallelGroup]</c> or <c>[ParallelLimiter]</c>.</summary>
    [Test]
    public Task ClassesOutOfTheParallelRun_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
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

            [ParallelLimiter<OneAtATime>]
            public class Outer
            {
                public class Inner
                {
                    [Test]
                    public async Task Nested()
                    {
                        using var capture = SpanCapture.ForSource("Shop.Orders");
                        await Assert.That(capture).HasSpan("order.place");
                    }
                }
            }

            [ParallelGroup("orders")]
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
                "The capture 'orders' is not scoped to the test's trace, so this assertion also sees the spans that tests running in parallel emit on its sources: create it with InCurrentTrace()");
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
