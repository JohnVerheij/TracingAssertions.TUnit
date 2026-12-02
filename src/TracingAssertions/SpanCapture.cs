using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace TracingAssertions;

/// <summary>
/// Disposable, per-test capture of <see cref="Activity"/> spans emitted by one or more
/// <see cref="ActivitySource"/>s. Starts a raw <see cref="ActivityListener"/> sampling at
/// <see cref="ActivitySamplingResult.AllDataAndRecorded"/> by default (the <c>ForSource</c> and
/// <c>ForSources</c> overloads accept another <see cref="ActivitySamplingResult"/>) and collects every
/// stopped activity from the listened source(s), or, once scoped with <see cref="InCurrentTrace"/>, those of one trace.
/// Disposing detaches the listener.
/// </summary>
/// <remarks>
/// <para>
/// No OpenTelemetry SDK or exporter pipeline is involved: capture is a BCL
/// <see cref="ActivityListener"/> over an <see cref="ActivitySource"/> matched by name, so the type
/// is AOT-safe and carries no NuGet runtime dependency (<c>System.Diagnostics.DiagnosticSource</c>
/// is in the shared framework).
/// </para>
/// <para>
/// Create one per test with a <see langword="using"/> statement for isolation; the listener stops
/// collecting and detaches when disposed. The query helpers (<see cref="FindByOperationName"/>,
/// <see cref="FindByOperationNameAndTag"/>, <see cref="ChildrenOf"/>) read the captured set without
/// advancing any clock.
/// </para>
/// <para>
/// The listener is process-wide: while the capture is active, it also collects the spans that other
/// code, including tests running in parallel, emits on the listened sources. To keep such tests
/// independent, scope the capture to the test's trace with <see cref="InCurrentTrace"/>, serialize the
/// tests that share a source, or start a root <see cref="Activity"/> in the test and query its children
/// with <see cref="ChildrenOf"/>.
/// </para>
/// </remarks>
public sealed class SpanCapture : IDisposable
{
    /// <summary>The operation name of the root activity <see cref="InCurrentTrace"/> starts when the test has no
    /// current activity.</summary>
    internal const string RootOperationName = "TracingAssertions.CurrentTrace";

    private readonly ActivityListener _listener;
    private readonly ConcurrentQueue<Activity> _captured = new();
    private TraceScope? _scope;

    /// <summary>Serializes <see cref="InCurrentTrace"/> and <see cref="Dispose"/>: of two calls at the same time one scopes
    /// the capture and the other throws without disposing it, and a root that a call starts is always stopped. Listeners
    /// are told of the root's start and stop under it; one that disposes the capture on the same thread (the lock is
    /// reentrant) makes <see cref="InCurrentTrace"/> stop the root and throw.</summary>
    private readonly Lock _gate = new();

    /// <summary>Whether the capture was disposed: set by <see cref="Dispose"/>, after which
    /// <see cref="InCurrentTrace"/> throws. Read and written under <see cref="_gate"/>.</summary>
    private bool _disposed;

    /// <summary>The message for a second <see cref="InCurrentTrace"/> call, checked before the current activity, so a
    /// capture in use is never disposed by it.</summary>
    private const string AlreadyScoped = "The capture is already scoped to a trace.";
    private int _ignored;

    private SpanCapture(Func<ActivitySource, bool> shouldListenTo, ActivitySamplingResult sampling)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = shouldListenTo,
            Sample = (ref ActivityCreationOptions<ActivityContext> options) => SampleInScope(ref options, sampling),
            SampleUsingParentId = (ref ActivityCreationOptions<string> options) => SampleInScope(ref options, sampling),
            ActivityStopped = OnStopped,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    /// <summary>Starts capturing spans from every <see cref="ActivitySource"/> whose
    /// <see cref="ActivitySource.Name"/> equals <paramref name="sourceName"/> (ordinal), sampling at
    /// <see cref="ActivitySamplingResult.AllDataAndRecorded"/>.</summary>
    /// <param name="sourceName">The activity-source name to listen to.</param>
    /// <returns>A disposable capture; dispose it (ideally via <see langword="using"/>) to detach the
    /// listener at the end of the test.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourceName"/> is <see langword="null"/>.</exception>
    public static SpanCapture ForSource(string sourceName)
        => ForSource(sourceName, ActivitySamplingResult.AllDataAndRecorded);

    /// <summary>Starts capturing spans from every <see cref="ActivitySource"/> whose
    /// <see cref="ActivitySource.Name"/> equals <paramref name="sourceName"/> (ordinal), at the given
    /// <paramref name="sampling"/> result.</summary>
    /// <remarks>The default <see cref="ForSource(string)"/> forces
    /// <see cref="ActivitySamplingResult.AllDataAndRecorded"/>, so code that branches on
    /// <see cref="Activity.IsAllDataRequested"/> takes the recorded path under test (except a span of another trace once
    /// the capture is scoped with <see cref="InCurrentTrace"/>, which it does not sample). Pass a
    /// lower result (for example <see cref="ActivitySamplingResult.PropagationData"/>) to exercise the
    /// not-fully-sampled branch. Note that an activity's effective sampling is the maximum requested by
    /// any active listener, so this lower result only takes effect when no other listener requests a
    /// higher one; a co-existing recording listener (for example an OpenTelemetry SDK pipeline) still
    /// raises the activity to fully recorded. <see cref="ActivitySamplingResult.None"/> creates no
    /// activity, so nothing is captured unless another listener samples it. With TUnit's HTML report on,
    /// a result below <see cref="ActivitySamplingResult.PropagationData"/> is raised to it, and a higher
    /// result applies only to spans outside the test's trace, because the report records the spans of a known
    /// test trace anyway. So a capture scoped with <see cref="InCurrentTrace"/> to the test's trace gets its spans
    /// fully recorded whatever the result.</remarks>
    /// <param name="sourceName">The activity-source name to listen to.</param>
    /// <param name="sampling">The sampling result the listener returns for every activity of the source (once scoped with
    /// <see cref="InCurrentTrace"/>, for every activity of its trace; the others get <see cref="ActivitySamplingResult.None"/>).
    /// <see cref="ActivitySamplingResult.None"/> creates no activity, so nothing is captured unless
    /// another listener samples it.</param>
    /// <returns>A disposable capture; dispose it (ideally via <see langword="using"/>) to detach the
    /// listener at the end of the test.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourceName"/> is <see langword="null"/>.</exception>
    public static SpanCapture ForSource(string sourceName, ActivitySamplingResult sampling)
    {
        ArgumentNullException.ThrowIfNull(sourceName);
        return new SpanCapture(source => string.Equals(source.Name, sourceName, StringComparison.Ordinal), sampling);
    }

    /// <summary>Starts capturing spans from any <see cref="ActivitySource"/> whose
    /// <see cref="ActivitySource.Name"/> is one of <paramref name="sourceNames"/> (ordinal), sampling
    /// at <see cref="ActivitySamplingResult.AllDataAndRecorded"/>.</summary>
    /// <param name="sourceNames">The activity-source names to listen to. An empty array captures
    /// nothing.</param>
    /// <returns>A disposable capture; dispose it (ideally via <see langword="using"/>) to detach the
    /// listener at the end of the test.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourceNames"/> is
    /// <see langword="null"/>.</exception>
    public static SpanCapture ForSources(params string[] sourceNames)
        => ForSources(ActivitySamplingResult.AllDataAndRecorded, sourceNames);

    /// <summary>Starts capturing spans from any <see cref="ActivitySource"/> whose
    /// <see cref="ActivitySource.Name"/> is one of <paramref name="sourceNames"/> (ordinal), at the
    /// given <paramref name="sampling"/> result (see <see cref="ForSource(string, ActivitySamplingResult)"/>
    /// for why this matters).</summary>
    /// <param name="sampling">The sampling result the listener returns for every activity of the source (once scoped with
    /// <see cref="InCurrentTrace"/>, for every activity of its trace; the others get <see cref="ActivitySamplingResult.None"/>).
    /// <see cref="ActivitySamplingResult.None"/> creates no activity, so nothing is captured unless
    /// another listener samples it.</param>
    /// <param name="sourceNames">The activity-source names to listen to. An empty array captures
    /// nothing.</param>
    /// <returns>A disposable capture; dispose it (ideally via <see langword="using"/>) to detach the
    /// listener at the end of the test.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sourceNames"/> is
    /// <see langword="null"/>.</exception>
    public static SpanCapture ForSources(ActivitySamplingResult sampling, params string[] sourceNames)
    {
        ArgumentNullException.ThrowIfNull(sourceNames);
        var set = new HashSet<string>(sourceNames, StringComparer.Ordinal);
        return new SpanCapture(source => set.Contains(source.Name), sampling);
    }

    /// <summary>
    /// Keeps only the spans of the current trace: the trace of <see cref="Activity.Current"/> when the call is made,
    /// or, when there is none, of a root activity that this capture starts and stops when it is disposed. Spans of
    /// other traces, such as those of a test running in parallel on the same source, are left out, also those that
    /// stopped between the creation of the capture and this call, and the listener no longer samples them. Call it
    /// right after <c>ForSource</c> or <c>ForSources</c>, before the work starts:
    /// <c>using var capture = SpanCapture.ForSource("Shop.Orders").InCurrentTrace();</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Inside a TUnit test, <see cref="Activity.Current"/> is the test's own activity while TUnit's HTML report is on
    /// (the default), so the capture keeps the spans of that test. With the report off and no other activity open,
    /// the capture starts its own root, <c>TracingAssertions.CurrentTrace</c>, which becomes the parent of the spans
    /// the test starts until the capture is disposed. Because the call is synchronous, that root stays current for
    /// the code that calls it; a capture created inside an awaited <see langword="async"/> method, a constructor or
    /// a hook does not hand its root to the test body, so create it in the test method.
    /// </para>
    /// <para>
    /// A span is in the trace when the code that starts it runs in the test's execution context, or receives the
    /// trace through propagation (a request from TUnit's <c>TestWebApplicationFactory</c> carries it). Not in the
    /// trace: work started without the execution context, a host or service started before the capture (its
    /// background spans), a consumer that starts a new root for a message, a request through a client that does not
    /// propagate the trace, and a span with hierarchical ids, which carry no trace id. When spans were left out, a
    /// failure of a capture-level assertion, or of <c>HasChildSpan</c> or <c>HasChildSpanCount</c>, says how many,
    /// which hints at, but does not prove, a span that went to another trace: other work on the source, such as a
    /// host's background spans, counts too. Dispose the capture in the flow that created it (a
    /// <see langword="using"/> declaration): the root it started stays current only there. Stop the spans the test
    /// starts before the capture is disposed: a span still running when the root stops makes that stopped root current
    /// again when it stops itself. A negative or zero-count assertion on a scoped capture covers the trace only: a span
    /// the code starts outside it (work queued without the execution context, a request through a client that does not
    /// send the trace) is not in the capture, so pair such an assertion with a positive one on the same flow.
    /// </para>
    /// <para>
    /// When a listener throws when told of the start of the root the call starts, the call stops the root, leaves no
    /// activity current and disposes the capture, so a chained call leaks no listener, and lets the listener's
    /// exception through, whatever its type. When a listener throws when told of the stop as well, the call throws an
    /// <see cref="AggregateException"/> with both.
    /// </para>
    /// </remarks>
    /// <returns>This capture.</returns>
    /// <exception cref="InvalidOperationException">The capture is already scoped to a trace (of two calls at the same
    /// time, one scopes it and the other throws, and the capture stays in use), or, on a capture not yet scoped, the
    /// current activity uses hierarchical ids, which carry no trace id. In the second case the capture is disposed before
    /// the exception: chained after <c>ForSource</c>, it is not yet held by the caller, and its listener would sample the
    /// source for the rest of the process.</exception>
    /// <exception cref="ObjectDisposedException">The capture is disposed, also by a call on hierarchical ids at the same
    /// time, or by a listener told of the start of the root the call starts (the call stops the root first).</exception>
    public SpanCapture InCurrentTrace()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_scope is not null)
                throw new InvalidOperationException(AlreadyScoped);

            var current = Activity.Current;
            if (current is { IdFormat: not ActivityIdFormat.W3C })
            {
                DisposeUnderGate();
                throw new InvalidOperationException("The current activity uses hierarchical ids, which carry no trace id: InCurrentTrace needs a W3C activity, or none.");
            }

            TraceScope scope;
            try
            {
                scope = current is null ? new TraceScope() : new TraceScope(current.TraceId);
            }
            catch
            {
                // A listener threw when told of the root's start, which stopped the root again: dispose the capture,
                // which a chained call does not hand to the caller.
                DisposeUnderGate();
                throw;
            }

            // A listener told of the root's start can dispose the capture on this thread.
            if (_disposed)
                scope.Release();
            ObjectDisposedException.ThrowIf(_disposed, this);

            Volatile.Write(ref _scope, scope);
            return this;
        }
    }

    /// <summary>The spans captured so far, in completion (activity-stopped) order. Each access
    /// returns a snapshot. A capture scoped with <see cref="InCurrentTrace"/> holds the spans of its trace
    /// only.</summary>
    public IReadOnlyList<Activity> Captured
    {
        get
        {
            var spans = _captured.ToArray();
            return Volatile.Read(ref _scope) is { } scope ? Array.FindAll(spans, scope.Holds) : spans;
        }
    }

    /// <summary>The number of spans captured so far, read without copying the capture the way <see cref="Captured"/>
    /// does; the count assertions use it so that a large capture stays cheap to assert on.</summary>
    internal int CapturedCount => Volatile.Read(ref _scope) is { } scope ? _captured.Count(scope.Holds) : _captured.Count;

    /// <summary>The number of spans of the listened sources that a capture scoped with <see cref="InCurrentTrace"/> left
    /// out because they were in another trace: those it declined to sample once scoped, created by another listener or
    /// not, and those it had captured before the scope was set. A span of another trace that started before the scope
    /// and stopped after it is left out without being counted. 0 for a capture that is not scoped.</summary>
    internal int IgnoredFromOtherTraces
        => Volatile.Read(ref _ignored) + (Volatile.Read(ref _scope) is { } scope ? _captured.Count(span => !scope.Holds(span)) : 0);

    /// <summary>Returns the captured spans, in completion order, without the spans of other traces once the capture is
    /// scoped (those that stopped before the scope was set are still in the queue).</summary>
    /// <returns>The spans.</returns>
    private IEnumerable<Activity> Spans()
        => Volatile.Read(ref _scope) is { } scope ? _captured.Where(scope.Holds) : _captured;

    /// <summary>Keeps a stopped span, or counts it as left out when the capture is scoped to another
    /// trace.</summary>
    /// <param name="activity">The stopped span.</param>
    private void OnStopped(Activity activity)
    {
        // A span of another trace that started after the scope was set was counted when the capture declined to
        // sample it; another listener may still have created it.
        if (Volatile.Read(ref _scope) is { } scope && !scope.Holds(activity))
            return;

        _captured.Enqueue(activity);
    }

    /// <summary>Returns the sampling result for a span about to start: the capture's, or, once the capture is scoped,
    /// <see cref="ActivitySamplingResult.None"/> for a span of another trace, which it counts as left out. So the capture
    /// does not make another test's spans recorded, and a span no listener creates still counts. The trace id is read
    /// only once scoped: reading it gives a root span its id.</summary>
    /// <typeparam name="T">The type of the parent: a context, or a parent id.</typeparam>
    /// <param name="options">The creation options of the span.</param>
    /// <param name="sampling">The sampling result of the capture.</param>
    /// <returns>The sampling result.</returns>
    private ActivitySamplingResult SampleInScope<T>(ref ActivityCreationOptions<T> options, ActivitySamplingResult sampling)
    {
        if (Volatile.Read(ref _scope) is not { } scope || options.TraceId == scope.TraceId)
            return sampling;

        Interlocked.Increment(ref _ignored);
        return ActivitySamplingResult.None;
    }

    /// <summary>Returns the first captured span whose <see cref="Activity.OperationName"/> equals
    /// <paramref name="operationName"/> (ordinal), or <see langword="null"/> if none matches.</summary>
    /// <param name="operationName">The operation name to look for.</param>
    /// <returns>The matching span, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="operationName"/> is
    /// <see langword="null"/>.</exception>
    public Activity? FindByOperationName(string operationName)
    {
        ArgumentNullException.ThrowIfNull(operationName);
        return FindIn(Spans(), operationName);
    }

    /// <summary>Selects the first of <paramref name="spans"/> whose operation name equals
    /// <paramref name="operationName"/> (ordinal). A caller that holds one snapshot of the capture uses this to
    /// decide and to describe a failure from that same snapshot.</summary>
    /// <param name="spans">The spans to search.</param>
    /// <param name="operationName">The operation name to look for.</param>
    /// <returns>The first matching span, or <see langword="null"/>.</returns>
    internal static Activity? FindIn(IEnumerable<Activity> spans, string operationName)
        => spans.FirstOrDefault(
            span => string.Equals(span.OperationName, operationName, StringComparison.Ordinal));

    /// <summary>Selects the first of <paramref name="spans"/> whose operation name equals
    /// <paramref name="operationName"/> and whose tag <paramref name="tagKey"/> matches
    /// <paramref name="tagValue"/> (see <see cref="FindByOperationNameAndTag"/>).</summary>
    /// <param name="spans">The spans to search.</param>
    /// <param name="operationName">The operation name to look for.</param>
    /// <param name="tagKey">The tag key to inspect.</param>
    /// <param name="tagValue">The expected tag value.</param>
    /// <returns>The first matching span, or <see langword="null"/>.</returns>
    internal static Activity? FindIn(IEnumerable<Activity> spans, string operationName, string tagKey, object tagValue)
        => spans.FirstOrDefault(
            span => string.Equals(span.OperationName, operationName, StringComparison.Ordinal)
                && TagValueEquals(span.GetTagItem(tagKey), tagValue));

    /// <summary>Returns the first captured span whose <see cref="Activity.OperationName"/> equals
    /// <paramref name="operationName"/> and that carries a tag <paramref name="tagKey"/> whose value
    /// matches <paramref name="tagValue"/>, or <see langword="null"/> if none matches. Tag values are
    /// compared by their invariant <see cref="object.ToString"/> form, matching how spans carry
    /// heterogeneously-typed tag values.</summary>
    /// <param name="operationName">The operation name to look for.</param>
    /// <param name="tagKey">The tag key to inspect.</param>
    /// <param name="tagValue">The expected tag value (compared by invariant <c>ToString</c>).</param>
    /// <returns>The matching span, or <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="operationName"/>,
    /// <paramref name="tagKey"/>, or <paramref name="tagValue"/> is <see langword="null"/>.</exception>
    public Activity? FindByOperationNameAndTag(string operationName, string tagKey, object tagValue)
    {
        ArgumentNullException.ThrowIfNull(operationName);
        ArgumentNullException.ThrowIfNull(tagKey);
        ArgumentNullException.ThrowIfNull(tagValue);
        return FindIn(Spans(), operationName, tagKey, tagValue);
    }

    /// <summary>Returns the captured spans that are direct children of <paramref name="parent"/>, found by the
    /// relationship rules of the span ids in use (see the remarks).</summary>
    /// <remarks>With W3C activity ids (the .NET default) a child is a span whose
    /// <see cref="Activity.ParentSpanId"/> equals <paramref name="parent"/>'s <see cref="Activity.SpanId"/> and that
    /// shares its <see cref="Activity.TraceId"/>. With <see cref="ActivityIdFormat.Hierarchical"/> ids, where those
    /// are all default, a child is a span whose <see cref="Activity.ParentId"/> equals the parent's
    /// <see cref="Activity.Id"/>. A hierarchical span is never the child of a W3C span or the reverse.</remarks>
    /// <param name="parent">The parent span.</param>
    /// <returns>The direct children, in completion order (possibly empty).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="parent"/> is <see langword="null"/>.</exception>
    public IReadOnlyList<Activity> ChildrenOf(Activity parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return ChildrenIn(Spans(), parent);
    }

    /// <summary>Selects the direct children of <paramref name="parent"/> among <paramref name="spans"/>, by the
    /// relationship rules of <see cref="ChildrenOf(Activity)"/>. A caller that holds one snapshot of the capture
    /// uses this to derive the children and the rest of a message from that same snapshot.</summary>
    /// <param name="spans">The spans to search.</param>
    /// <param name="parent">The parent span.</param>
    /// <returns>The direct children in the order of <paramref name="spans"/>.</returns>
    internal static IReadOnlyList<Activity> ChildrenIn(IEnumerable<Activity> spans, Activity parent)
        => spans.Where(span => SpanRelations.IsChildOf(span, parent)).ToArray();

    /// <summary>Compares a span's tag value (as returned by <see cref="Activity.GetTagItem"/>) against
    /// an expected value by their invariant <see cref="object.ToString"/> form. A
    /// <see langword="null"/> actual (absent tag) never matches.</summary>
    internal static bool TagValueEquals(object? actual, object expected)
    {
        if (actual is null)
        {
            return false;
        }

        return string.Equals(
            Convert.ToString(actual, CultureInfo.InvariantCulture),
            Convert.ToString(expected, CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    /// <summary>Detaches the listener, and stops the root activity that <see cref="InCurrentTrace"/> started, if
    /// any.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            DisposeUnderGate();
        }
    }

    /// <summary>Marks the capture disposed, detaches the listener and stops the root, if any; the caller holds
    /// <see cref="_gate"/>.</summary>
    private void DisposeUnderGate()
    {
        _disposed = true;
        _listener.Dispose();
        _scope?.Release();
    }

    /// <summary>The trace a capture is scoped to, and the root activity the capture started for it, if the test had no
    /// current activity.</summary>
    private sealed class TraceScope
    {
        /// <summary>Scopes to the trace of an activity that is already current, which its owner stops and
        /// disposes.</summary>
        /// <param name="traceId">The trace id of the current activity.</param>
        internal TraceScope(ActivityTraceId traceId) => TraceId = traceId;

        /// <summary>Starts a root activity, which becomes the current activity of the caller, and scopes to its
        /// trace.</summary>
        internal TraceScope()
        {
            Root = new Activity(RootOperationName);
            Root.SetIdFormat(ActivityIdFormat.W3C);
            try
            {
                Root.Start();
            }
            catch (Exception started)
            {
                // The root became current before the listeners were told of its start.
                ReleaseAfterFailedStart(started);
                throw;
            }

            TraceId = Root.TraceId;
        }

        /// <summary>Stops the root after a listener threw when told of its start. When a listener throws when told of the
        /// stop as well, throws both exceptions together, so the cause is not lost.</summary>
        /// <param name="started">The exception of the start.</param>
        /// <exception cref="AggregateException">A listener threw when told of the stop.</exception>
        private void ReleaseAfterFailedStart(Exception started)
        {
            try
            {
                Release();
            }
            catch (Exception stopped)
            {
                throw new AggregateException(started, stopped);
            }
        }

        /// <summary>Gets the trace id of the spans the capture keeps: the trace of the current activity, or of the
        /// root.</summary>
        internal ActivityTraceId TraceId { get; }

        /// <summary>Gets the root activity the capture started, or <see langword="null"/> when the trace is the current
        /// activity's.</summary>
        internal Activity? Root { get; }

        /// <summary>Stops the root, if the capture started one. When the root is current, no activity is current
        /// afterwards, as before the root started; another current activity stays current. Both hold also when a
        /// listener throws when told of the stop.</summary>
        internal void Release()
        {
            if (Root is null)
                return;

            var current = Activity.Current;
            try
            {
                Root.Stop();
            }
            finally
            {
                Activity.Current = ReferenceEquals(current, Root) ? null : current;
            }
        }

        /// <summary>Returns whether <paramref name="span"/> is in the trace, which its trace id
        /// tells.</summary>
        /// <param name="span">The span.</param>
        /// <returns><see langword="true"/> when its trace id is the scope's.</returns>
        internal bool Holds(Activity span) => span.TraceId == TraceId;
    }
}
