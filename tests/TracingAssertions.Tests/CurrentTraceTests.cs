using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace TracingAssertions.Tests;

/// <summary>
/// Tests for <see cref="SpanCapture.InCurrentTrace"/> (v0.5.0): the capture keeps the spans of the current trace and
/// leaves the others out, also those that stopped before the call; every query reads the kept spans only; with no
/// current activity the capture starts a root and stops it when disposed; once scoped, the capture does not sample
/// the spans of other traces; and the rules (twice, hierarchical ids).
/// </summary>
/// <remarks>Each test adds a listener that creates every span of its source at <see cref="ActivitySamplingResult.PropagationData"/>,
/// so a span of another trace exists, and stops, whatever other listener (TUnit's HTML report) runs.</remarks>
[Category("Smoke")]
[Timeout(10_000)]
internal sealed class CurrentTraceTests
{
    /// <summary>Calls <see cref="SpanCapture.InCurrentTrace"/> and returns what it threw.</summary>
    /// <param name="capture">The capture.</param>
    /// <returns>The exception, or <see langword="null"/> when the call scoped the capture.</returns>
    private static InvalidOperationException? CallInCurrentTrace(SpanCapture capture)
    {
        try
        {
            _ = capture.InCurrentTrace();
            return null;
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }

    /// <summary>Signals <paramref name="barrier"/> and waits for the other thread, on a thread a test starts itself. A
    /// cancellation of the test ends the wait without an exception, which on that thread would end the test process;
    /// the test thread throws it after it joins the threads.</summary>
    /// <param name="barrier">The barrier.</param>
    /// <param name="ct">The token of the test.</param>
    /// <returns><see langword="false"/> when the test was canceled first.</returns>
    private static bool Arrive(Barrier barrier, CancellationToken ct)
    {
        try
        {
            barrier.SignalAndWait(ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Adds a listener that creates every span of <paramref name="source"/> at <paramref name="sampling"/>.</summary>
    /// <param name="source">The source.</param>
    /// <param name="sampling">The sampling result.</param>
    /// <returns>The listener; dispose it to remove it.</returns>
    private static ActivityListener Creating(ActivitySource source, ActivitySamplingResult sampling)
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = candidate => ReferenceEquals(candidate, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => sampling,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    /// <summary>Starts and stops a span in a new trace, as a test running in parallel would, and returns whether all
    /// its data was requested.</summary>
    /// <param name="source">The source.</param>
    /// <param name="name">The operation name.</param>
    /// <returns><see langword="true"/> when the span was recorded with all data.</returns>
    private static bool InOtherTrace(ActivitySource source, string name)
    {
        using var none = new NoCurrentActivity();
        using var span = source.StartActivity(name);
        return span!.IsAllDataRequested;
    }

    [Test]
    public async Task Scoped_KeepsTheSpansOfTheCurrentTrace_InEveryQuery(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.Keep");
        using var creating = Creating(source, ActivitySamplingResult.PropagationData);
        using var root = new Activity("test");
        root.Start();
        using var capture = SpanCapture.ForSource(source.Name).InCurrentTrace();

        using (var mine = source.StartActivity("mine"))
            mine!.SetTag("order.id", 7);
        await Task.Run(() =>
        {
            using var later = source.StartActivity("mine.async");
        }, ct);
        InOtherTrace(source, "theirs");
        using (new NoCurrentActivity())
        {
            using var theirs = source.StartActivity("mine");
            theirs!.SetTag("order.id", 7);
        }

        await Assert.That(capture.Captured.Select(static span => span.OperationName)).IsEquivalentTo(["mine", "mine.async"]);
        await Assert.That(capture.FindByOperationName("theirs")).IsNull();
        await Assert.That(capture.FindByOperationNameAndTag("mine", "order.id", 7)!.TraceId).IsEqualTo(root.TraceId);
        await Assert.That(capture.ChildrenOf(root).Count).IsEqualTo(2);
    }

    [Test]
    public async Task ASpanOfAnotherTrace_ThatStoppedBeforeTheCall_IsLeftOut(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.Before");
        using var creating = Creating(source, ActivitySamplingResult.PropagationData);
        using var root = new Activity("test");
        root.Start();
        using var capture = SpanCapture.ForSource(source.Name);
        InOtherTrace(source, "theirs");
        using (source.StartActivity("mine.early"))
        {
            // In the current trace before the call: kept.
        }

        _ = capture.InCurrentTrace();

        await Assert.That(capture.Captured.Select(static span => span.OperationName)).IsEquivalentTo(["mine.early"]);
        await Assert.That(capture.FindByOperationName("theirs")).IsNull();
    }

    [Test]
    public async Task WithoutACurrentActivity_TheCaptureStartsARoot_AndStopsIt(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.Root");
        using var creating = Creating(source, ActivitySamplingResult.PropagationData);
        using var none = new NoCurrentActivity();
        Activity root;
        using (var capture = SpanCapture.ForSource(source.Name).InCurrentTrace())
        {
            root = Activity.Current!;
            using (source.StartActivity("mine"))
            {
                // A child of the root the capture started.
            }

            await Assert.That(root.OperationName).IsEqualTo("TracingAssertions.CurrentTrace");
            await Assert.That(root.IdFormat).IsEqualTo(ActivityIdFormat.W3C);
            await Assert.That(capture.ChildrenOf(root).Count).IsEqualTo(1);
        }

        await Assert.That(root.IsStopped).IsTrue();
        await Assert.That(Activity.Current).IsNull();
    }

    /// <summary>Once scoped, the capture does not sample the spans of other traces, and samples those of its own. The
    /// root starts outside the test's trace: TUnit's HTML report records every span of a test's trace whatever the
    /// capture returns, and creates the others at <see cref="ActivitySamplingResult.PropagationData"/> only.</summary>
    [Test]
    public async Task Scoped_DoesNotSampleTheSpansOfOtherTraces(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.Sampling");
        using var creating = Creating(source, ActivitySamplingResult.PropagationData);
        using var none = new NoCurrentActivity();
        using var root = new Activity("test");
        root.Start();
        bool otherWhileScoped;
        bool mineWhileScoped;
        bool otherByIdWhileScoped;
        bool mineByIdWhileScoped;
        using (SpanCapture.ForSource(source.Name).InCurrentTrace())
        {
            otherWhileScoped = InOtherTrace(source, "theirs");
            using var mine = source.StartActivity("mine");
            mineWhileScoped = mine!.IsAllDataRequested;

            // A parent given as a W3C id string takes the other sampling path.
            using (new NoCurrentActivity())
            {
                using var otherById = source.StartActivity(
                    "theirs.by-id", ActivityKind.Server, $"00-{ActivityTraceId.CreateRandom()}-{ActivitySpanId.CreateRandom()}-01");
                otherByIdWhileScoped = otherById!.IsAllDataRequested;
                using var mineById = source.StartActivity("mine.by-id", ActivityKind.Server, $"00-{root.TraceId}-{root.SpanId}-01");
                mineByIdWhileScoped = mineById!.IsAllDataRequested;
            }
        }

        bool otherUnscoped;
        using (SpanCapture.ForSource(source.Name))
            otherUnscoped = InOtherTrace(source, "theirs");

        await Assert.That(otherWhileScoped).IsFalse();
        await Assert.That(mineWhileScoped).IsTrue();
        await Assert.That(otherByIdWhileScoped).IsFalse();
        await Assert.That(mineByIdWhileScoped).IsTrue();
        await Assert.That(otherUnscoped).IsTrue();
    }

    [Test]
    public async Task Dispose_WhileAnotherActivityIsCurrent_KeepsItCurrent(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var none = new NoCurrentActivity();
        using var capture = SpanCapture.ForSource("TracingAssertions.Tests.CurrentTrace.Dispose").InCurrentTrace();
        var root = Activity.Current!;
        using var outer = new Activity("outer");
        outer.Start();

        capture.Dispose();

        await Assert.That(root.IsStopped).IsTrue();
        await Assert.That(Activity.Current).IsSameReferenceAs(outer);
    }

    [Test]
    public async Task InCurrentTrace_CalledAtOnceFromTwoThreads_ScopesOnce(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var root = new Activity("test");
        root.Start();
        var failures = 0;
        for (var i = 0; i < 200; i++)
        {
            using var capture = SpanCapture.ForSource("TracingAssertions.Tests.CurrentTrace.Race");
            using var start = new Barrier(2);
            void Scope()
            {
                if (!Arrive(start, ct))
                    return;

                try
                {
                    _ = capture.InCurrentTrace();
                }
                catch (InvalidOperationException)
                {
                    Interlocked.Increment(ref failures);
                }
            }

            var first = new Thread(Scope);
            var second = new Thread(Scope);
            first.Start();
            second.Start();
            first.Join();
            second.Join();
            ct.ThrowIfCancellationRequested();
        }

        await Assert.That(failures).IsEqualTo(200);
    }

    /// <summary>A call on hierarchical ids at the same time as a call that scopes the capture: when the scoping call wins,
    /// the other throws as already scoped and the capture stays in use; when the hierarchical call wins, it disposes the
    /// capture and the scoping call throws as disposed. Never does the scoping call return a disposed capture.</summary>
    [Test]
    public async Task InCurrentTrace_OnHierarchicalIds_AtOnceWithAScopingCall_NeverDisposesTheWinner(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var root = new Activity("test");
        root.Start();
        var wrong = 0;
        for (var i = 0; i < 200; i++)
        {
            using var capture = SpanCapture.ForSource("TracingAssertions.Tests.CurrentTrace.HierarchicalRace");
            using var start = new Barrier(2);
            Exception? scoping = null;
            Exception? hierarchical = null;
            var first = new Thread(() =>
            {
                if (Arrive(start, ct))
                    scoping = CallInCurrentTrace(capture);
            });
            first.Start();
            Thread second;
            using (ExecutionContext.SuppressFlow())
            {
                second = new Thread(() =>
                {
                    using var span = new Activity("hierarchical");
                    span.SetIdFormat(ActivityIdFormat.Hierarchical);
                    span.Start();
                    if (Arrive(start, ct))
                        hierarchical = CallInCurrentTrace(capture);
                });
                second.Start();
            }

            first.Join();
            second.Join();
            ct.ThrowIfCancellationRequested();
            var after = CallInCurrentTrace(capture);
            var scopingWon = scoping is null
                && hierarchical is { Message: "The capture is already scoped to a trace." }
                && after is { Message: "The capture is already scoped to a trace." };
            var hierarchicalWon = scoping is ObjectDisposedException
                && hierarchical is { Message: var message } && message.Contains("hierarchical ids", StringComparison.Ordinal)
                && after is ObjectDisposedException;
            if (!scopingWon && !hierarchicalWon)
                Interlocked.Increment(ref wrong);
        }

        await Assert.That(wrong).IsEqualTo(0);
    }

    [Test]
    public async Task InCurrentTrace_Twice_OrOnHierarchicalIds_Throws(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.Rules");
        using var root = new Activity("test");
        root.Start();
        using var scoped = SpanCapture.ForSource(source.Name).InCurrentTrace();

        await Assert.That(() => scoped.InCurrentTrace()).Throws<InvalidOperationException>()
            .WithMessageContaining("already scoped", StringComparison.Ordinal);

        using var none = new NoCurrentActivity();
        using var hierarchical = new Activity("hierarchical");
        hierarchical.SetIdFormat(ActivityIdFormat.Hierarchical);
        hierarchical.Start();
        using var capture = SpanCapture.ForSource(source.Name);

        await Assert.That(() => capture.InCurrentTrace()).Throws<InvalidOperationException>()
            .WithMessageContaining("hierarchical ids", StringComparison.Ordinal);

        // A capture in use is never disposed by a second call, also on hierarchical ids: "already scoped" is checked
        // first, and the capture still keeps the spans of its trace.
        await Assert.That(() => scoped.InCurrentTrace()).Throws<InvalidOperationException>()
            .WithMessageContaining("already scoped", StringComparison.Ordinal);
        source.StartActivity("still", ActivityKind.Internal, root.Context)?.Dispose();
        await Assert.That(scoped.FindByOperationName("still")).IsNotNull();
    }

    /// <summary>On hierarchical ids the capture disposes itself before it throws, so a chained call leaves no listener
    /// behind: a span started afterwards is not captured. A disposed capture throws on the call.</summary>
    [Test]
    public async Task InCurrentTrace_OnHierarchicalIds_DisposesTheCapture(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.Leak");
        using var creating = Creating(source, ActivitySamplingResult.AllDataAndRecorded);
        using var none = new NoCurrentActivity();
        var capture = SpanCapture.ForSource(source.Name);
        using (var hierarchical = new Activity("hierarchical"))
        {
            hierarchical.SetIdFormat(ActivityIdFormat.Hierarchical);
            hierarchical.Start();
            await Assert.That(() => capture.InCurrentTrace()).Throws<InvalidOperationException>();
        }

        source.StartActivity("after")?.Dispose();

        var disposed = SpanCapture.ForSource(source.Name);
        disposed.Dispose();

        await Assert.That(capture.Captured).IsEmpty();
        await Assert.That(() => capture.InCurrentTrace()).Throws<ObjectDisposedException>();
        await Assert.That(() => disposed.InCurrentTrace()).Throws<ObjectDisposedException>();
    }

    /// <summary>A second dispose stops nothing more and keeps the current activity; a span still running when the root
    /// stops makes the stopped root current again when it stops itself, as the docs say.</summary>
    [Test]
    public async Task Dispose_Twice_AndASpanRunningAtDispose_BehaveAsDocumented(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var none = new NoCurrentActivity();
        var capture = SpanCapture.ForSource("TracingAssertions.Tests.CurrentTrace.Twice").InCurrentTrace();
        var root = Activity.Current!;
        using var running = new Activity("running");
        running.Start();

        capture.Dispose();
        capture.Dispose();
        var afterDispose = Activity.Current;
        running.Stop();

        await Assert.That(root.IsStopped).IsTrue();
        await Assert.That(afterDispose).IsSameReferenceAs(running);
        await Assert.That(Activity.Current).IsSameReferenceAs(root);
    }

    /// <summary>A listener told of the root's start that disposes the capture on the same thread: the call stops the
    /// root it started and throws, instead of returning a disposed capture with a running root.</summary>
    [Test]
    public async Task InCurrentTrace_DisposedByAListenerOfTheRoot_StopsTheRootAndThrows(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var none = new NoCurrentActivity();
        var capture = SpanCapture.ForSource("TracingAssertions.Tests.CurrentTrace.Reentrant");
        var thread = -1;
        Activity? started = null;
        using var disposing = new ActivityListener
        {
            ShouldListenTo = source => source.Name.Length is 0,
            ActivityStarted = activity =>
            {
                if (Environment.CurrentManagedThreadId == Volatile.Read(ref thread)
                    && string.Equals(activity.OperationName, "TracingAssertions.CurrentTrace", StringComparison.Ordinal))
                {
                    started = activity;
                    capture.Dispose();
                }
            },
        };
        ActivitySource.AddActivityListener(disposing);

        Volatile.Write(ref thread, Environment.CurrentManagedThreadId);
        var thrown = CallInCurrentTrace(capture);
        Volatile.Write(ref thread, -1);

        await Assert.That(thrown).IsTypeOf<ObjectDisposedException>();
        await Assert.That(started).IsNotNull();
        await Assert.That(started!.IsStopped).IsTrue();
        await Assert.That(Activity.Current).IsNull();
    }

    /// <summary>A listener that throws when told of the root's start, and in the second case of its stop as well: the
    /// call stops the root, leaves no activity current and disposes the capture before the listener's exception goes on
    /// (both together in the second case), so a chained call leaves no listener behind.</summary>
    /// <param name="throwOnStop">Whether the listener throws when told of the root's stop too.</param>
    /// <param name="ct">The token of the test.</param>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task InCurrentTrace_AListenerThrowsOnTheRootsStart_StopsTheRootAndDisposesTheCapture(bool throwOnStop, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.ThrowingListener." + throwOnStop);
        using var creating = Creating(source, ActivitySamplingResult.AllDataAndRecorded);
        using var none = new NoCurrentActivity();
        var capture = SpanCapture.ForSource(source.Name);
        var thread = -1;
        Activity? started = null;
        bool IsTheRoot(Activity activity)
            => Environment.CurrentManagedThreadId == Volatile.Read(ref thread)
                && string.Equals(activity.OperationName, "TracingAssertions.CurrentTrace", StringComparison.Ordinal);
        using var throwing = new ActivityListener
        {
            ShouldListenTo = candidate => candidate.Name.Length is 0,
            ActivityStarted = activity =>
            {
                if (!IsTheRoot(activity))
                    return;

                started = activity;
                throw new InvalidOperationException("Told of the start.");
            },
            ActivityStopped = activity =>
            {
                if (throwOnStop && IsTheRoot(activity))
                    throw new InvalidOperationException("Told of the stop.");
            },
        };
        ActivitySource.AddActivityListener(throwing);

        Volatile.Write(ref thread, Environment.CurrentManagedThreadId);
        Exception? thrown = null;
        try
        {
            _ = capture.InCurrentTrace();
        }
        catch (InvalidOperationException exception)
        {
            thrown = exception;
        }
        catch (AggregateException exception)
        {
            thrown = exception;
        }

        Volatile.Write(ref thread, -1);
        var current = Activity.Current;
        source.StartActivity("after")?.Dispose();
        var messages = thrown is AggregateException aggregate
            ? string.Join(" | ", aggregate.InnerExceptions.Select(inner => inner.Message))
            : thrown?.Message;

        await Assert.That(messages).IsEqualTo(throwOnStop ? "Told of the start. | Told of the stop." : "Told of the start.");
        await Assert.That(started).IsNotNull();
        await Assert.That(started!.IsStopped).IsTrue();
        await Assert.That(current).IsNull();
        await Assert.That(capture.Captured).IsEmpty();
        await Assert.That(() => capture.InCurrentTrace()).Throws<ObjectDisposedException>();
    }

    /// <summary>The root a capture starts carries no Recorded flag, so the chosen sampling result decides what its
    /// spans record; a call that loses to a capture already scoped starts no root on its own flow.</summary>
    [Test]
    public async Task WithoutACurrentActivity_TheRootIsNotRecorded_AndALosingCallStartsNoRoot(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var none = new NoCurrentActivity();
        using var capture = SpanCapture.ForSource("TracingAssertions.Tests.CurrentTrace.Loser").InCurrentTrace();
        var root = Activity.Current;
        Activity? currentAfterLosing = root;
        Exception? lost = null;
        Thread other;
        using (ExecutionContext.SuppressFlow())
        {
            other = new Thread(() =>
            {
                try
                {
                    _ = capture.InCurrentTrace();
                }
                catch (InvalidOperationException exception)
                {
                    lost = exception;
                }

                currentAfterLosing = Activity.Current;
            });
            other.Start();
        }

        other.Join();

        await Assert.That(root!.OperationName).IsEqualTo("TracingAssertions.CurrentTrace");
        await Assert.That(root.Recorded).IsFalse();
        await Assert.That(lost).IsNotNull();
        await Assert.That(currentAfterLosing).IsNull();
    }

    /// <summary>A dispose on another thread at the same time as a call that starts a root: either the call scopes the
    /// capture and the dispose stops its root, or the dispose comes first and the call throws without starting one. A
    /// root that a call starts is always stopped.</summary>
    [Test]
    public async Task Dispose_AtOnceWithACallThatStartsARoot_AlwaysStopsTheRoot(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var wrong = 0;
        for (var i = 0; i < 200; i++)
        {
            using var capture = SpanCapture.ForSource("TracingAssertions.Tests.CurrentTrace.DisposeRace");
            using var start = new Barrier(2);
            Exception? thrown = null;
            Activity? root = null;
            Thread scoping;
            using (ExecutionContext.SuppressFlow())
            {
                // Started without the execution context, the thread has no current activity: the call starts a root.
                scoping = new Thread(() =>
                {
                    if (!Arrive(start, ct))
                        return;

                    thrown = CallInCurrentTrace(capture);
                    root = Activity.Current;
                });
                scoping.Start();
            }

            var disposing = new Thread(() =>
            {
                if (Arrive(start, ct))
                    capture.Dispose();
            });
            disposing.Start();
            scoping.Join();
            disposing.Join();
            ct.ThrowIfCancellationRequested();

            var scopedThenStopped = thrown is null
                && root is { OperationName: "TracingAssertions.CurrentTrace", IsStopped: true };
            var disposedFirst = thrown is ObjectDisposedException && root is null;
            if (!scopedThenStopped && !disposedFirst)
                Interlocked.Increment(ref wrong);
        }

        await Assert.That(wrong).IsEqualTo(0);
    }

    /// <summary>A capture of several sources, scoped to the current trace, keeps the spans of that trace from each
    /// source.</summary>
    [Test]
    public async Task ForSources_Scoped_KeepsTheSpansOfTheTraceFromEverySource(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var first = new ActivitySource("TracingAssertions.Tests.CurrentTrace.SourcesA");
        using var second = new ActivitySource("TracingAssertions.Tests.CurrentTrace.SourcesB");
        using var creatingFirst = Creating(first, ActivitySamplingResult.PropagationData);
        using var creatingSecond = Creating(second, ActivitySamplingResult.PropagationData);
        using var capture = SpanCapture.ForSources(first.Name, second.Name).InCurrentTrace();

        first.StartActivity("mine.a")?.Dispose();
        second.StartActivity("mine.b")?.Dispose();
        _ = InOtherTrace(first, "theirs.a");
        _ = InOtherTrace(second, "theirs.b");

        await Assert.That(capture.Captured.Select(static span => span.OperationName)).IsEquivalentTo(["mine.a", "mine.b"]);
    }

    /// <summary>A scoped capture with a lower sampling result samples the spans of its trace at that result. The capture
    /// starts its own root, outside any test's trace, so TUnit's HTML report does not record its spans.</summary>
    [Test]
    public async Task Scoped_WithALowerSamplingResult_SamplesTheSpansOfItsTraceAtThatResult(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.Tests.CurrentTrace.LowerSampling");
        using var none = new NoCurrentActivity();
        using var capture = SpanCapture.ForSource(source.Name, ActivitySamplingResult.PropagationData).InCurrentTrace();

        bool allData;
        using (var mine = source.StartActivity("mine"))
            allData = mine!.IsAllDataRequested;

        await Assert.That(allData).IsFalse();
        await Assert.That(capture.FindByOperationName("mine")).IsNotNull();
    }
}
