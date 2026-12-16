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

    /// <summary>A whole-capture assertion called as a static method is reported as its extension form is, also with its
    /// arguments named in another order, which puts the receiver after the other argument.</summary>
    [Test]
    public Task StaticCalls_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            using Generated = TUnit.Assertions.Extensions.SpanCaptureAssertions;

            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Generated.HasSpan(Assert.That({|TRACEA002:capture|}), "order.place");
                    await Generated.HasSpan(operationName: "order.place", source: Assert.That({|TRACEA002:capture|}));
                    await Generated.HasNoSpan(operationName: "order.refund", source: Assert.That({|TRACEA002:capture|}));
                    await Generated.HasSpanCount(expected: 1, source: Assert.That({|TRACEA002:capture|}));
                }
            }
            """], cancellationToken);

    /// <summary><c>Captured</c>, <c>FindByOperationName(...)</c> and <c>SpanTreeRenderer.Render(capture)</c> read the
    /// whole capture as <c>HasSpan</c> and <c>HasSpanCount</c> do, and are reported at the capture. Reads of a part of it
    /// (<c>FindByOperationNameAndTag</c>, <c>ChildrenOf</c>, <c>HasChildSpan</c>, <c>HasChildSpanCount</c>), other
    /// members, and calls of TUnit's and TracingAssertions'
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
                    await Assert.That(span).HasChildSpan(capture, "order.pay");
                    await Assert.That(span).HasChildSpanCount(capture, 1);
                    await Assert.That(capture).IsNotNull();
                    await Assert.That((object)capture).IsNotNull();
                    Console.WriteLine($"{place} {tree} {tagged} {byTag} {children.Count} {hash}");
                }
            }
            """], cancellationToken);

    /// <summary>A name taken with <see langword="nameof"/> neither reads the capture nor hands it on: the read after it is
    /// reported, and only that one.</summary>
    [Test]
    public Task NamesOfTheCapture_AreNotReads(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    Console.WriteLine(nameof(capture.Captured) + nameof(capture) + nameof(capture.FindByOperationName) + nameof(capture.Captured.Count));
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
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
                public async Task HeldAsDisposable()
                {
                    using IDisposable scoped = SpanCapture.ForSource("Shop.Orders");
                    ((SpanCapture)scoped).InCurrentTrace();
                    await Assert.That((SpanCapture)scoped).HasSpanCount(1);
                    using IDisposable unscoped = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That((SpanCapture)unscoped).HasSpanCount(1);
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

    /// <summary>Reported: <c>[ParallelLimiter&lt;T&gt;]</c> on the method or a base class. It caps how many tests run at
    /// once; on TUnit 1.92.1 such a test ran at the same time as a test without a constraint.</summary>
    [Test]
    public Task ParallelLimiters_AreReported(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Methods
            {
                [Test, ParallelLimiter<OneAtATime>]
                public async Task Limited()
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

    /// <summary>Left alone: a test alone in its <c>[ParallelGroup]</c>, on the method, its class or a base class. TUnit
    /// 1.92.1 runs each group after the tests without a constraint and the keyed ones, one group after another, so such a
    /// test overlaps only the tests of its own group. Alone also with one <c>[Arguments]</c> row, and as the test of an
    /// abstract class that one class inherits.</summary>
    [Test]
    public Task TestsAloneInTheirGroup_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class Methods
            {
                [Test, ParallelGroup("orders")]
                public async Task Grouped()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, ParallelGroup("payments"), Arguments("payment.charge")]
                public async Task OneRow(string name)
                {
                    using var capture = SpanCapture.ForSource("Shop.Payments");
                    await Assert.That(capture).HasSpan(name);
                }
            }

            [ParallelGroup("refunds")]
            public class GroupedClass
            {
                [Test]
                public async Task Grouped()
                {
                    using var capture = SpanCapture.ForSource("Shop.Refunds");
                    await Assert.That(capture).HasSpan("order.refund");
                }
            }

            [ParallelGroup("shipping")]
            public abstract class GroupedBase
            {
            }

            public class GroupedDerived : GroupedBase
            {
                [Test]
                public async Task Grouped()
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship");
                }
            }

            public abstract class StockTestsBase
            {
                [Test, ParallelGroup("stock")]
                public async Task Reserves()
                {
                    using var capture = SpanCapture.ForSource("Shop.Stock");
                    await Assert.That(capture).HasSpan("stock.reserve");
                }
            }

            [InheritsTests]
            public class StockTests : StockTestsBase
            {
            }
            """], cancellationToken);

    /// <summary>Reported: a test whose <c>[ParallelGroup]</c> holds another test of the project, which can emit on the
    /// same source at the same time: another test with the group key, and the test of an abstract class that two
    /// classes inherit.</summary>
    [Test]
    public Task TestsThatShareTheirGroup_AreReported(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test, ParallelGroup("orders")]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }

            [ParallelGroup("orders")]
            public class OtherOrderTests
            {
                [Test]
                public Task Cancels() => Task.CompletedTask;
            }

            public abstract class StockTestsBase
            {
                [Test, ParallelGroup("stock")]
                public async Task Reserves()
                {
                    using var capture = SpanCapture.ForSource("Shop.Stock");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("stock.reserve");
                }
            }

            [InheritsTests]
            public class SqlStockTests : StockTestsBase
            {
            }

            [InheritsTests]
            public class MemoryStockTests : StockTestsBase
            {
            }
            """], cancellationToken);

    /// <summary>Reported: a test alone in its <c>[ParallelGroup]</c> that TUnit runs more than once, at the same time:
    /// with <c>[Repeat]</c>, or with more than one <c>[Arguments]</c> row on the method or on its class.</summary>
    [Test]
    public Task TestsThatRunMoreThanOnceInTheirGroup_AreReported(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class Methods
            {
                [Test, ParallelGroup("payments"), Repeat(2)]
                public async Task Repeated()
                {
                    using var capture = SpanCapture.ForSource("Shop.Payments");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("payment.charge");
                }

                [Test, ParallelGroup("refunds"), Arguments("order.refund"), Arguments("order.void")]
                public async Task Rows(string name)
                {
                    using var capture = SpanCapture.ForSource("Shop.Refunds");
                    await Assert.That({|TRACEA002:capture|}).HasSpan(name);
                }
            }

            [ParallelGroup("shipping"), Arguments("eu"), Arguments("us")]
            public class ShippingTests(string region)
            {
                [Test]
                public async Task Ships()
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }
            }
            """], cancellationToken);

    /// <summary>The nearest <c>[ParallelGroup]</c> is the test's group, as TUnit reads it: the method's before the
    /// class's, the class's before a base class's. A test whose class names a group but whose method names another is
    /// in the method's group only, so it neither shares the class's group nor leaves its own.</summary>
    [Test]
    public Task NearestGroup_IsTheTestsGroup(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class LoneTests
            {
                [Test, ParallelGroup("lone")]
                public async Task Alone()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            [ParallelGroup("lone")]
            public class ElsewhereTests
            {
                [Test, ParallelGroup("other")]
                public Task Elsewhere() => Task.CompletedTask;
            }

            [ParallelGroup("class")]
            public class MethodGroupTests
            {
                [Test, ParallelGroup("orders")]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }

            public class OrderTests
            {
                [Test, ParallelGroup("orders")]
                public Task Cancels() => Task.CompletedTask;
            }

            [ParallelGroup("shipping")]
            public abstract class ShippingTestsBase
            {
            }

            [ParallelGroup("eu")]
            public class EuShippingTests : ShippingTestsBase
            {
                [Test]
                public async Task Ships()
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship");
                }
            }

            public class UsShippingTests : ShippingTestsBase
            {
                [Test]
                public Task Ships() => Task.CompletedTask;
            }
            """], cancellationToken);

    /// <summary>Left alone: a test whose group's other tests carry <c>[NotInParallel]</c> too, on the method or the
    /// class. TUnit 1.92.1 runs those after every plain group, so they never overlap the test.</summary>
    [Test]
    public Task GroupMatesWithNotInParallel_DoNotShareTheGroup(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class MixTests
            {
                [Test, ParallelGroup("mix")]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            public class KeyedMixTests
            {
                [Test, ParallelGroup("mix"), NotInParallel("Shop.Orders")]
                public Task Keyed() => Task.CompletedTask;
            }

            [ParallelGroup("mix"), NotInParallel]
            public class SerialMixTests
            {
                [Test]
                public Task Serial() => Task.CompletedTask;
            }
            """], cancellationToken);

    /// <summary>The runs of a test alone in its group: a <c>[MatrixDataSource]</c> runs it once per combination of the
    /// values its parameters' <c>[Matrix(...)]</c> list, so two values are two runs (reported) and one value each is one
    /// run (left alone); values the attributes do not list (<c>[MatrixMethod]</c>) and a <c>[Matrix(null)]</c> count as
    /// one. The nearest <c>[Repeat(n)]</c> runs the test n + 1 times, so a class with <c>[Repeat(2)]</c> runs its tests
    /// three times (reported), and a <c>[Repeat(0)]</c> on one of them makes that one run once.</summary>
    [Test]
    public Task MatrixRowsAndRepeats_InALoneGroup(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class MatrixTests
            {
                [Test, ParallelGroup("two"), MatrixDataSource]
                public async Task TwoRows([Matrix("eu", "us")] string region, [Matrix("a")] string other)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region + other);
                }

                [Test, ParallelGroup("one"), MatrixDataSource]
                public async Task OneRow(
                    [Matrix("eu"), System.ComponentModel.Description("region")] string region,
                    [Matrix(null)] string? none,
                    [MatrixMethod<MatrixTests>(nameof(Regions))] string fromMethod)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region + none + fromMethod);
                }

                public static IEnumerable<string> Regions() => ["eu"];
            }

            [Repeat(2)]
            public class RepeatTests
            {
                [Test, ParallelGroup("once"), Repeat(0)]
                public async Task Once()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, ParallelGroup("thrice")]
                public async Task Thrice()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>A base test that the class inheriting it overrides is not run by that class, whether the override has
    /// <c>[Test]</c> or not: TUnit 1.92.1 runs an override with <c>[Test]</c> as a test of the class and an override
    /// without it not at all. So the override with <c>[Test]</c> is alone in its group, the base tests, which no class
    /// runs, are left alone, and the test beside the override without <c>[Test]</c> is alone in its group.</summary>
    [Test]
    public Task OverriddenBaseTests_DoNotRunInTheClass(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public abstract class OrderTestsBase
            {
                [Test]
                public virtual async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            [InheritsTests, ParallelGroup("orders")]
            public class OrderTests : OrderTestsBase
            {
                [Test]
                public override async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            public abstract class PaymentTestsBase
            {
                [Test]
                public virtual async Task Charges()
                {
                    using var capture = SpanCapture.ForSource("Shop.Payments");
                    await Assert.That(capture).HasSpan("payment.charge");
                }
            }

            [InheritsTests, ParallelGroup("payments")]
            public class PaymentTests : PaymentTestsBase
            {
                public override Task Charges() => Task.CompletedTask;
            }

            public class RefundTests
            {
                [Test, ParallelGroup("payments")]
                public async Task Refunds()
                {
                    using var capture = SpanCapture.ForSource("Shop.Payments");
                    await Assert.That(capture).HasSpan("payment.refund");
                }
            }
            """], cancellationToken);

    /// <summary>A test that TUnit skips never runs: <c>[Skip]</c> on the method or its class leaves it alone and keeps it
    /// out of its group, so the test beside it is alone in the group. A class derived from
    /// <c>[Skip]</c> can decide at run time not to skip, so such a test is reported.</summary>
    [Test]
    public Task SkippedTests_DoNotRun(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test, ParallelGroup("orders")]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, ParallelGroup("orders"), Skip("Not yet.")]
                public async Task Refunds()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.refund");
                }

                [Test, OnSundays]
                public async Task Ships()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship");
                }
            }

            [Skip("Not yet.")]
            public class PaymentTests
            {
                [Test]
                public async Task Charges()
                {
                    using var capture = SpanCapture.ForSource("Shop.Payments");
                    await Assert.That(capture).HasSpan("payment.charge");
                }
            }

            public sealed class OnSundaysAttribute() : SkipAttribute("Runs on Sundays.")
            {
                public override Task<bool> ShouldSkip(TestRegisteredContext context)
                    => Task.FromResult(DateTime.Today.DayOfWeek != DayOfWeek.Sunday);
            }
            """], cancellationToken);

    /// <summary>TUnit 1.92.1 runs an <c>[Explicit]</c> test only when the filter matches explicit tests and no others, so
    /// it never overlaps an ordinary test: on the method or through its class, in a group or not, it is left alone, and it
    /// is no group mate, so the test beside it is alone in its group. Explicit tests that one filter matches can overlap
    /// each other; the rule does not look at that.</summary>
    [Test]
    public Task ExplicitTests_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test, ParallelGroup("orders")]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }

                [Test, ParallelGroup("orders"), Explicit]
                public async Task Rebuilds()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.rebuild");
                }

                [Test, Explicit]
                public async Task Archives()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.archive");
                }
            }

            [Explicit]
            public class ImportTests
            {
                [Test, ParallelGroup("orders")]
                public async Task Imports()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.import");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a skipped test of an abstract class that no class inherits, and a test of an abstract class
    /// whose only inheriting class TUnit skips.</summary>
    [Test]
    public Task SkippedInheritedTests_DoNotRun(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public abstract class StockTestsBase
            {
                [Test, Skip("Not yet.")]
                public async Task Reserves()
                {
                    using var capture = SpanCapture.ForSource("Shop.Stock");
                    await Assert.That(capture).HasSpan("stock.reserve");
                }
            }

            public abstract class RefundTestsBase
            {
                [Test]
                public async Task Refunds()
                {
                    using var capture = SpanCapture.ForSource("Shop.Refunds");
                    await Assert.That(capture).HasSpan("order.refund");
                }
            }

            [InheritsTests, Skip("Not yet.")]
            public class RefundTests : RefundTestsBase
            {
            }
            """], cancellationToken);

    /// <summary>The rows of a <c>[MatrixDataSource]</c>: the combinations of the values its parameters'
    /// <c>[Matrix(...)]</c> list less their <c>Excluding</c> values, less those equal to a <c>[MatrixExclusion]</c>. One
    /// row is one run (left alone); more are reported.</summary>
    [Test]
    public Task MatrixExclusions_RemoveRows(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class ShippingTests
            {
                [Test, ParallelGroup("excluded"), MatrixDataSource, MatrixExclusion("us")]
                public async Task Excluded([Matrix("eu", "us")] string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("excluding"), MatrixDataSource]
                public async Task Excluding([Matrix("eu", "us", Excluding = new object[] { "us" })] string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("pairs"), MatrixDataSource, MatrixExclusion("eu", 1)]
                public async Task Pairs([Matrix("eu", "us")] string region, [Matrix(1, 2)] int count)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpanCount(count);
                }

                [Test, ParallelGroup("token"), MatrixDataSource, MatrixExclusion("us")]
                public async Task WithAToken([Matrix("eu", "us")] string region, CancellationToken cancellationToken)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("nullrow"), MatrixDataSource, MatrixExclusion(null)]
                public async Task NullRow([Matrix("eu", null)] string? region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("nothing"), MatrixDataSource]
                public async Task NothingExcluded([Matrix("eu", "us", Excluding = null)] string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }
            }
            """], cancellationToken);

    /// <summary>Reported: a <c>[MatrixExclusion]</c> that no row equals removes none. That is one of another value, of a
    /// value of another type or of another number of values, and the same exclusion given again.</summary>
    [Test]
    public Task MatrixExclusions_ThatEqualNoRow_RemoveNone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class ShippingTests
            {
                [Test, ParallelGroup("unmatched"), MatrixDataSource, MatrixExclusion("apac")]
                public async Task Unmatched([Matrix("eu", "us")] string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("mismatched"), MatrixDataSource, MatrixExclusion(2L), MatrixExclusion(2, 1), MatrixExclusion(null)]
                public async Task Mismatched([Matrix(1, 2)] int count)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpanCount(count);
                }

                [Test, ParallelGroup("repeated"), MatrixDataSource, MatrixExclusion(3), MatrixExclusion(3)]
                public async Task RepeatedExclusion([Matrix(1, 2, 3)] int count)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpanCount(count);
                }
            }
            """], cancellationToken);

    /// <summary>A value a <c>[Matrix(...)]</c> lists twice counts twice, unless <c>Excluding</c> is given, which leaves
    /// each value once (TUnit 1.92.1). An exclusion removes a value of a <c>[Matrix&lt;T&gt;(...)]</c> too, but no array,
    /// which equals no other array. A <c>[PairwiseDataSource]</c> takes the values from the same attributes. More than one
    /// row is reported.</summary>
    [Test]
    public Task ListedMatrixValues_CountAsTUnitGivesThem(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class MatrixValueTests
            {
                [Test, ParallelGroup("twice"), MatrixDataSource]
                public async Task Twice([Matrix("eu", "eu")] string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("once"), MatrixDataSource]
                public async Task Once([Matrix("eu", "eu", "us", Excluding = new object[] { "us" })] string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("typed"), MatrixDataSource, MatrixExclusion(2)]
                public async Task Typed([Matrix<int>(1, 2)] int count)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpanCount(count);
                }

                [Test, ParallelGroup("arrays"), MatrixDataSource, MatrixExclusion(new[] { 2 })]
                public async Task Arrays([Matrix(new[] { 1 }, new[] { 2 })] int[] counts)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpanCount(counts.Length);
                }

                [Test, ParallelGroup("pairwise"), PairwiseDataSource]
                public async Task Pairwise([Matrix("eu", "us")] string region, [Matrix(1)] int count)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region + count);
                }
            }
            """], cancellationToken);

    /// <summary>A <see langword="bool"/> or enum parameter of a matrix without listed values gets every value of its type,
    /// and <see langword="null"/> too when it is nullable (TUnit 1.92.1). More than one row is reported. A parameter of
    /// another type without values, which TUnit rejects, counts as one.</summary>
    [Test]
    public Task BoolAndEnumMatrixParameters_GetEveryValue(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public enum Region { Eu, Us }

            public enum Single { Only, Same = Only }

            public class MatrixValueTests
            {
                [Test, ParallelGroup("bool"), MatrixDataSource]
                public async Task Bool(bool express)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + express);
                }

                [Test, ParallelGroup("one bool"), MatrixDataSource, MatrixExclusion(true)]
                public async Task OneBool(bool express)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + express);
                }

                [Test, ParallelGroup("nullable bool"), MatrixDataSource, MatrixExclusion(true)]
                public async Task NullableBool(bool? express)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + express);
                }

                [Test, ParallelGroup("rejected"), MatrixDataSource]
                public async Task Rejected(string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("enum"), MatrixDataSource]
                public async Task Enum(Region region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("one enum"), MatrixDataSource]
                public async Task OneEnum([Matrix(Excluding = new object[] { Region.Us })] Region region, Single single)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region + single);
                }
            }
            """], cancellationToken);

    /// <summary>TUnit 1.92.1 converts the <c>Excluding</c> values of an enum parameter without listed values to the number
    /// type of the enum, so a <see langword="long"/> or the digits in a <see langword="string"/> exclude a member of an
    /// <see langword="int"/> enum. A value it cannot convert, which TUnit rejects, excludes none. A <c>[MatrixExclusion]</c> is not converted, so a
    /// <see langword="long"/> excludes no row there (reported).</summary>
    [Test]
    public Task EnumExclusions_AreConvertedOnlyInExcluding(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public enum Region { Eu, Us }

            public class ShippingTests
            {
                [Test, ParallelGroup("excluding"), MatrixDataSource]
                public async Task Excluding([Matrix(Excluding = new object[] { 1L })] Region region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("digits"), MatrixDataSource]
                public async Task Digits([Matrix(Excluding = new object[] { "1" })] Region region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("rejected"), MatrixDataSource]
                public async Task Rejected([Matrix(Excluding = new object[] { "Us", long.MaxValue, null })] Region region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("exclusion"), MatrixDataSource, MatrixExclusion(1L)]
                public async Task Exclusion(Region region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }
            }
            """], cancellationToken);

    /// <summary>A matrix has no row when a parameter has no value, here an enum whose members are all excluded. That is
    /// seen without building the combinations of the parameters before it, of which thirty <see langword="bool"/> ones
    /// give over a billion: the test would run into its timeout.</summary>
    [Test]
    public Task MatrixParameterWithoutValues_GivesNoRows(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public enum Region { Eu, Us }

            public class ShippingTests
            {
                [Test, ParallelGroup("none"), MatrixDataSource]
                public async Task Ships(
            """
            + string.Concat(Enumerable.Range(0, 30).Select(static index => "bool flag" + index.ToString(CultureInfo.InvariantCulture) + ", ")) + """
                    [Matrix(Excluding = new object[] { Region.Eu, Region.Us })] Region region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }
            }
            """], cancellationToken);

    /// <summary>An exclusion removes every row equal to it, so a value listed twice and excluded gives no row (left alone).
    /// When so many equal rows are excluded that building them all would take long, here over sixteen million, the matrix
    /// counts as more than one row (reported): the test would run into its timeout otherwise.</summary>
    [Test]
    public Task ExclusionOfRepeatedRows_IsFollowedUpToALimit(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public class ShippingTests
            {
                [Test, ParallelGroup("few"), MatrixDataSource, MatrixExclusion("eu")]
                public async Task Few([Matrix("eu", "eu")] string region)
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }

                [Test, ParallelGroup("many"), MatrixDataSource, MatrixExclusion(
            """
            + string.Join(", ", Enumerable.Repeat("false", 24)) + ")]\n    public async Task Many("
            + string.Join(", ", Enumerable.Range(0, 24).Select(static index => "[Matrix(false, false)] bool flag" + index.ToString(CultureInfo.InvariantCulture))) + """
                    )
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship");
                }
            }
            """], cancellationToken);

    /// <summary>A <c>[MatrixDataSource]</c> on the class runs its tests once per row of its constructor's parameters,
    /// less the rows equal to a <c>[MatrixExclusion]</c> on the class. More than one row is reported.</summary>
    [Test]
    public Task MatrixOnTheClass_RunsItsTestsPerRow(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            [MatrixDataSource]
            public class RegionTests([Matrix("eu", "us")] string region)
            {
                [Test, ParallelGroup("two regions")]
                public async Task Ships()
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.ship." + region);
                }
            }

            [MatrixDataSource, MatrixExclusion("us")]
            public class OneRegionTests([Matrix("eu", "us")] string region)
            {
                [Test, ParallelGroup("one region")]
                public async Task Ships()
                {
                    using var capture = SpanCapture.ForSource("Shop.Shipping");
                    await Assert.That(capture).HasSpan("order.ship." + region);
                }
            }
            """], cancellationToken);

    /// <summary>Reported: a test in the group of an attribute derived from <c>[ParallelGroup]</c>, which can give its base
    /// class any key, so the analyzer does not know which tests share the group; and a test in a plain group, which a test
    /// with such an attribute may share.</summary>
    [Test]
    public Task DerivedParallelGroups_ProveNothing(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            public sealed class OrdersAttribute(string label) : ParallelGroupAttribute("orders")
            {
                public string Label { get; } = label;
            }

            public class OrderTests
            {
                [Test, Orders("read")]
                public async Task Reads()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.read");
                }

                [Test, Orders("write")]
                public async Task Writes()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.write");
                }

                [Test, ParallelGroup("orders")]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: the only test of a project with <c>[assembly: ParallelGroup]</c>, which is alone in that
    /// group.</summary>
    [Test]
    public Task ParallelGroupOnTheAssembly_WithOneTest_IsItsOwn(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            [assembly: ParallelGroup("shop")]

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

    /// <summary>Reported: <c>[assembly: ParallelGroup]</c> puts every test of the project in one group, so two tests share
    /// it.</summary>
    [Test]
    public Task ParallelGroupOnTheAssembly_IsSharedByEveryTest(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new UnscopedCaptureAnalyzer(), [AnalyzerHarness.Usings + """
            [assembly: ParallelGroup("shop")]

            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That({|TRACEA002:capture|}).HasSpan("order.place");
                }

                [Test]
                public Task Cancels() => Task.CompletedTask;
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
    /// not run the tests and do not count. A generic abstract class too: TUnit 1.92.1 runs its tests under the
    /// attributes of the class that inherits them.</summary>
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

            public abstract class GenericOrderTestsBase<T>
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    await Assert.That(capture).HasSpan("order.place");
                }
            }

            [InheritsTests, NotInParallel]
            public class SerialGenericOrderTests : GenericOrderTestsBase<int>
            {
            }
            """], cancellationToken);

    /// <summary>Reported: a test of an abstract class that no class of the project inherits (the analyzer cannot see how
    /// it runs), and one that a class without <c>[NotInParallel]</c> inherits besides a serial one, also of a generic
    /// abstract class.</summary>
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

            [InheritsTests]
            public class ParallelGeneric : GenericBase<string>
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
