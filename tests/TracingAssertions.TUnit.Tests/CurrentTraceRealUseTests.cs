using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace TracingAssertions.TUnit.Tests;

/// <summary>
/// Real-use pass for v0.5.0: a service with a static <see cref="ActivitySource"/> that every test of the process
/// shares, as production code has, and captures scoped with <see cref="SpanCapture.InCurrentTrace"/>: parallel tests
/// next to an order of another flow each test starts itself, whole-capture assertions that would see the other
/// orders without the scope, a test without a current activity, work queued without the execution context, and a
/// failed order checked with <c>HasErrorStatus</c>.
/// </summary>
[Category("Smoke")]
[Timeout(10_000)]
internal sealed class CurrentTraceRealUseTests
{
    /// <summary>Places an order per test, the four tests at once when TUnit runs them in parallel, and always next to
    /// an order of another flow: the capture holds this test's two spans only.</summary>
    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    public async Task ParallelTests_OnAStaticSource_EachSeeTheirOwnOrder(int orderId, CancellationToken ct)
    {
        using var capture = SpanCapture.ForSource(OrderService.SourceName).InCurrentTrace();

        // An order of another flow, as a service started earlier would place one.
        Task other;
        using (ExecutionContext.SuppressFlow())
            other = Task.Run(() => OrderService.PlaceAsync(orderId + 100, fail: false), ct);
        await other;
        await OrderService.PlaceAsync(orderId, fail: false);

        await Assert.That(capture).HasSpanCount(2);
        var place = await Assert.That(capture).HasSpanWithTag("order.place", "order.id", orderId);
        await Assert.That(capture.FindByOperationNameAndTag("order.place", "order.id", orderId + 100)).IsNull();
        await Assert.That(capture.ChildrenOf(place).Count).IsEqualTo(1);
    }

    /// <summary>With no current activity (TUnit's HTML report off), the capture starts a root, and the order's spans are
    /// its children.</summary>
    [Test]
    public async Task WithoutATestActivity_TheCapturesRootParentsTheOrder(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var none = new NoCurrentActivity();
        using var capture = SpanCapture.ForSource(OrderService.SourceName).InCurrentTrace();
        var root = Activity.Current!;

        await OrderService.PlaceAsync(50, fail: false);

        await Assert.That(capture).HasSpanCount(2);
        await Assert.That(capture.FindByOperationName("order.place")!).IsChildOf(root);
    }

    /// <summary>Work queued without the execution context is not in the test's trace, so the capture does not keep its
    /// span.</summary>
    [Test]
    public async Task WorkQueuedWithoutTheExecutionContext_IsNotInTheTrace(CancellationToken ct)
    {
        using var capture = SpanCapture.ForSource(OrderService.SourceName).InCurrentTrace();
        // Nothing to dispose: a work item that outlives a timed-out wait completes it without throwing.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        ThreadPool.UnsafeQueueUserWorkItem(
            _ =>
            {
                OrderService.Audit();
                done.TrySetResult();
            },
            state: null);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
        await OrderService.PlaceAsync(60, fail: false);

        await Assert.That(capture).HasNoSpan("order.audit");
        await Assert.That(capture).HasSpanCount(2);
    }

    /// <summary>A failed order: the span is found by its tag and its status checked with the description the service
    /// set.</summary>
    [Test]
    public async Task AFailedOrder_HasTheErrorStatusTheServiceSet(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var capture = SpanCapture.ForSource(OrderService.SourceName).InCurrentTrace();

        await OrderService.PlaceAsync(70, fail: true);

        var place = await Assert.That(capture).HasSpanWithTag("order.place", "order.id", 70);
        await Assert.That(place).HasErrorStatus("Payment declined");
    }

    /// <summary>A service with a static source, as production code has.</summary>
    private static class OrderService
    {
        /// <summary>The name of the shared source.</summary>
        internal const string SourceName = "TracingAssertions.TUnit.Tests.RealUse.Orders";

        private static readonly ActivitySource Source = new(SourceName);

        /// <summary>Places an order: an <c>order.place</c> span with a child <c>order.charge</c> span started on the thread
        /// pool.</summary>
        /// <param name="orderId">The order id, set as the tag <c>order.id</c>.</param>
        /// <param name="fail">Whether the payment is declined, which sets the error status.</param>
        /// <returns>A task that completes when the order is placed.</returns>
        internal static async Task PlaceAsync(int orderId, bool fail)
        {
            using var place = Source.StartActivity("order.place");
            place?.SetTag("order.id", orderId);
            await Task.Run(() =>
            {
                using var charge = Source.StartActivity("order.charge");
            });
            if (fail)
                place?.SetStatus(ActivityStatusCode.Error, "Payment declined");
        }

        /// <summary>Writes an audit span, from code that may run without the caller's context.</summary>
        internal static void Audit()
        {
            using var audit = Source.StartActivity("order.audit");
        }
    }
}
