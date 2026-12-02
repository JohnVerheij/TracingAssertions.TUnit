using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace TracingAssertions.TUnit.Tests;

/// <summary>
/// Pins the v0.5.0 failure texts: <c>HasErrorStatus</c> for each status a span can have, and the note under a
/// capture-level failure of a capture scoped with <see cref="SpanCapture.InCurrentTrace"/> that left spans of other traces
/// out, on each capture-level assertion.
/// </summary>
[Category("Smoke")]
[Timeout(10_000)]
internal sealed class CurrentTraceAndStatusTests
{
    private const string Note = "\n(1 span(s) of the listened sources were in other traces and left out, because this capture keeps only the trace it was scoped to)";

    /// <summary>Returns a stopped span with the given status.</summary>
    /// <param name="status">The status.</param>
    /// <param name="description">The description, or <see langword="null"/>.</param>
    /// <returns>The span.</returns>
    private static Activity WithStatus(ActivityStatusCode status, string? description)
    {
        using var none = new NoCurrentActivity();
        var span = new Activity("pipeline");
        span.Start();
        span.SetStatus(status, description);
        span.Stop();
        return span;
    }

    [Test]
    public async Task HasErrorStatus_PassesOnTheDescription_AndNamesWhatTheSpanHad(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var failed = WithStatus(ActivityStatusCode.Error, "Pipeline failed");
        using var bare = WithStatus(ActivityStatusCode.Error, description: null);
        using var ok = WithStatus(ActivityStatusCode.Ok, "ignored by .NET for Ok");
        using var multiline = WithStatus(ActivityStatusCode.Error, "Card\ndeclined");
        using var empty = WithStatus(ActivityStatusCode.Error, string.Empty);
        using var unset = WithStatus(ActivityStatusCode.Unset, description: null);

        await Assert.That(failed).HasErrorStatus("Pipeline failed");
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(failed).HasErrorStatus("Card declined")))
            .IsEqualTo("Expected to have status Error with the expected description\nbut it had status Error with description 'Pipeline failed' (expected 'Card declined')");
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(bare).HasErrorStatus("Pipeline failed")))
            .IsEqualTo("Expected to have status Error with the expected description\nbut it had status Error without a description (expected 'Pipeline failed')");
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(ok).HasErrorStatus("Pipeline failed")))
            .IsEqualTo("Expected to have status Error with the expected description\nbut it had status Ok without a description (expected 'Pipeline failed')");
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(multiline).HasErrorStatus("Card\\ndeclined")))
            .IsEqualTo("Expected to have status Error with the expected description\nbut it had status Error with description 'Card\\ndeclined' (expected 'Card\\\\ndeclined')");
        // An empty description is a description: it matches only an empty expected one, and is quoted.
        await Assert.That(empty).HasErrorStatus(string.Empty);
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(empty).HasErrorStatus("Pipeline failed")))
            .IsEqualTo("Expected to have status Error with the expected description\nbut it had status Error with description '' (expected 'Pipeline failed')");
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(bare).HasErrorStatus(string.Empty)))
            .IsEqualTo("Expected to have status Error with the expected description\nbut it had status Error without a description (expected '')");
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(unset).HasErrorStatus("Pipeline failed")))
            .IsEqualTo("Expected to have status Error with the expected description\nbut it had status Unset without a description (expected 'Pipeline failed')");
        await Assert.That(() => SpanAssertions.HasErrorStatus(null!, "x")).Throws<ArgumentNullException>();
        await Assert.That(() => SpanAssertions.HasErrorStatus(failed, null!)).Throws<ArgumentNullException>();
    }

    [Test]
    public async Task ScopedCapture_CountsASpanOfAnotherTrace_ThatItDeclinedToSample(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.TUnit.Tests.CurrentTrace.Uncreated");
        using var root = new Activity("test");
        root.Start();
        using var capture = SpanCapture.ForSource(source.Name).InCurrentTrace();
        using (new NoCurrentActivity())
        {
            // The scoped capture declines it and counts it then: with TUnit's report on, the report creates it at
            // PropagationData, and with the report off no listener creates it. The count is the same either way.
            using var theirs = source.StartActivity("theirs");
        }

        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(capture).HasSpan("theirs")))
            .IsEqualTo("Expected to include a span named 'theirs'\nbut none did; no spans were captured" + Note);
    }

    [Test]
    public async Task ScopedCapture_HasChildSpanFailures_SayHowManySpansOfOtherTracesWereLeftOut(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.TUnit.Tests.CurrentTrace.Child");
        using var root = new Activity("test");
        root.Start();
        using var capture = SpanCapture.ForSource(source.Name).InCurrentTrace();
        using (new NoCurrentActivity())
        {
            using var theirs = source.StartActivity("theirs");
        }

        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(root).HasChildSpan(capture, "charge")))
            .IsEqualTo("Expected to have a child span named 'charge'\nbut it had no child spans; no spans were captured" + Note);
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(root).HasChildSpanCount(capture, 1)))
            .IsEqualTo("Expected to have 1 child span(s)\nbut it had no child spans; no spans were captured" + Note);
    }

    [Test]
    public async Task ScopedCapture_Failures_SayHowManySpansOfOtherTracesWereLeftOut(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var source = new ActivitySource("TracingAssertions.TUnit.Tests.CurrentTrace.Note");
        using var creating = new ActivityListener
        {
            ShouldListenTo = candidate => ReferenceEquals(candidate, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.PropagationData,
        };
        ActivitySource.AddActivityListener(creating);
        using var root = new Activity("test");
        root.Start();
        using var capture = SpanCapture.ForSource(source.Name).InCurrentTrace();
        using (source.StartActivity("mine"))
        {
            // In the trace of the test: kept.
        }

        using (new NoCurrentActivity())
        {
            using var theirs = source.StartActivity("theirs");
        }

        const string Tree = "captured spans:\n  mine [Internal, Unset]";
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(capture).HasSpan("theirs")))
            .IsEqualTo("Expected to include a span named 'theirs'\nbut none did; " + Tree + Note);
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(capture).HasNoSpan("mine")))
            .IsEqualTo("Expected to include no span named 'mine'\nbut at least one did; " + Tree + Note);
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(capture).HasSpanCount(2)))
            .IsEqualTo("Expected to contain 2 span(s)\nbut it contained 1; " + Tree + Note);
        await Assert.That(await FailureText.OfAsync(async () => await Assert.That(capture).HasSpanWithTag("mine", "order.id", 7)))
            .IsEqualTo("Expected to include a span named 'mine' with tag 'order.id' with the expected value\nbut none did (the value looked for was '7'); captured spans:\n  mine [Internal, Unset]" + Note);
    }
}
