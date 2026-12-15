using System.Threading;
using System.Threading.Tasks;
using TracingAssertions.Analyzers;
using TracingAssertions.CodeFixes;

namespace TracingAssertions.TUnit.Tests.Analyzers;

/// <summary>Tests for <see cref="ErrorStatusInTwoStepsCodeFixProvider"/> and <see cref="UnscopedCaptureCodeFixProvider"/>:
/// the exact text after the fix, one diagnostic at a time and all at once.</summary>
[Category("Smoke")]
[Timeout(60_000)]
internal sealed class CodeFixTests
{
    /// <summary>The two statements become one <c>HasErrorStatus</c> with the description of the <c>IsEqualTo</c>, the
    /// first statement's leading trivia and the last one's trailing trivia.</summary>
    [Test]
    public Task ErrorStatus_StatusFirst_BecomesHasErrorStatus(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new ErrorStatusInTwoStepsAnalyzer(),
            new ErrorStatusInTwoStepsCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Check(Activity span)
                {
                    // The order failed.
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("Payment declined");|} // the reason
                    await Assert.That(span).HasTag("order.id");
                }
            }
            """,
            AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Check(Activity span)
                {
                    // The order failed.
                    await Assert.That(span).HasErrorStatus("Payment declined"); // the reason
                    await Assert.That(span).HasTag("order.id");
                }
            }
            """,
            cancellationToken);

    /// <summary>With the description first, the merged statement takes the first statement's place; the span expression
    /// is the one of the <c>HasStatus</c>, so <c>span!</c> stays.</summary>
    [Test]
    public Task ErrorStatus_DescriptionFirst_TakesTheFirstPlace(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new ErrorStatusInTwoStepsAnalyzer(),
            new ErrorStatusInTwoStepsCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class Spans
            {
                private const string Declined = "Payment declined";

                public async Task Check(SpanCapture capture)
                {
                    var span = capture.FindByOperationName("order.place");
                    {|TRACEA001:await Assert.That(span?.StatusDescription).IsEqualTo(Declined);
                    await Assert.That(span!).HasStatus(ActivityStatusCode.Error);|}
                }
            }
            """,
            AnalyzerHarness.Usings + """
            public class Spans
            {
                private const string Declined = "Payment declined";

                public async Task Check(SpanCapture capture)
                {
                    var span = capture.FindByOperationName("order.place");
                    await Assert.That(span!).HasErrorStatus(Declined);
                }
            }
            """,
            cancellationToken);

    /// <summary>Explicit type arguments are kept, and every pair of a document is fixed, in a block of
    /// <c>Assert.Multiple</c> and in a switch section.</summary>
    [Test]
    public Task ErrorStatus_SeveralPairs_AreAllFixed(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new ErrorStatusInTwoStepsAnalyzer(),
            new ErrorStatusInTwoStepsCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Check(Activity place, Activity pay, int step)
                {
                    using (Assert.Multiple())
                    {
                        {|TRACEA001:await Assert.That(place).HasStatus<Activity>(ActivityStatusCode.Error);
                        await Assert.That(place.StatusDescription).IsEqualTo("Out of stock");|}
                        {|TRACEA001:await Assert.That(pay.StatusDescription).IsEqualTo("Payment declined");
                        await Assert.That(pay).HasStatus(ActivityStatusCode.Error);|}
                    }

                    switch (step)
                    {
                        case 1:
                            {|TRACEA001:await Assert.That(pay).HasStatus(ActivityStatusCode.Error);
                            await Assert.That(pay.StatusDescription).IsEqualTo("Retry");|}
                            break;
                    }
                }
            }
            """,
            AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Check(Activity place, Activity pay, int step)
                {
                    using (Assert.Multiple())
                    {
                        await Assert.That(place).HasErrorStatus<Activity>("Out of stock");
                        await Assert.That(pay).HasErrorStatus("Payment declined");
                    }

                    switch (step)
                    {
                        case 1:
                            await Assert.That(pay).HasErrorStatus("Retry");
                            break;
                    }
                }
            }
            """,
            cancellationToken);

    /// <summary>A description that every <c>[Arguments]</c> of the test gives as a string is merged like a constant.</summary>
    [Test]
    public Task ErrorStatus_DataDrivenDescription_BecomesHasErrorStatus(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new ErrorStatusInTwoStepsAnalyzer(),
            new ErrorStatusInTwoStepsCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class Spans
            {
                private readonly Activity _span = new("order.place");

                [Test]
                [Arguments("Payment declined")]
                [Arguments("Out of stock")]
                public async Task Fails(string expected)
                {
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);|}
                }
            }
            """,
            AnalyzerHarness.Usings + """
            public class Spans
            {
                private readonly Activity _span = new("order.place");

                [Test]
                [Arguments("Payment declined")]
                [Arguments("Out of stock")]
                public async Task Fails(string expected)
                {
                    await Assert.That(_span).HasErrorStatus(expected);
                }
            }
            """,
            cancellationToken);

    /// <summary>A pair inside a lambda that a statement of another pair holds, in its expected description or in the text
    /// of its <c>Assert.That</c>, is fixed on its own. The other pair is left alone (its description is computed, its
    /// <c>Assert.That</c> has a second argument), so no merge holds another one and fixing all at once gives the same
    /// text as one at a time.</summary>
    [Test]
    public Task ErrorStatus_PairInsideAnotherPair_OnlyTheInnerIsFixed(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new ErrorStatusInTwoStepsAnalyzer(),
            new ErrorStatusInTwoStepsCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Check(Activity order, Activity payment)
                {
                    await Assert.That(order).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(order.StatusDescription).IsEqualTo(Expected(async () =>
                    {
                        {|TRACEA001:await Assert.That(payment).HasStatus(ActivityStatusCode.Error);
                        await Assert.That(payment.StatusDescription).IsEqualTo("Payment declined");|}
                    }));
                    await Assert.That(order, Text(async () =>
                    {
                        {|TRACEA001:await Assert.That(payment.StatusDescription).IsEqualTo("Payment declined");
                        await Assert.That(payment).HasStatus(ActivityStatusCode.Error);|}
                    })).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(order.StatusDescription).IsEqualTo("Out of stock");
                }

                private static string Expected(Func<Task> check) => "Out of stock";

                private static string Text(Func<Task> check) => "order";
            }
            """,
            AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Check(Activity order, Activity payment)
                {
                    await Assert.That(order).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(order.StatusDescription).IsEqualTo(Expected(async () =>
                    {
                        await Assert.That(payment).HasErrorStatus("Payment declined");
                    }));
                    await Assert.That(order, Text(async () =>
                    {
                        await Assert.That(payment).HasErrorStatus("Payment declined");
                    })).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(order.StatusDescription).IsEqualTo("Out of stock");
                }

                private static string Expected(Func<Task> check) => "Out of stock";

                private static string Text(Func<Task> check) => "order";
            }
            """,
            cancellationToken);

    /// <summary>The reads of the whole capture outside an assertion (<c>FindByOperationName</c>, <c>Captured</c>,
    /// <c>SpanTreeRenderer.Render</c>) lead to the same single edit where the capture is created.</summary>
    [Test]
    public Task UnscopedCapture_Reads_AreScopedWhereTheCaptureIsCreated(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new UnscopedCaptureAnalyzer(),
            new UnscopedCaptureCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders");
                    var place = {|TRACEA002:capture|}.FindByOperationName("order.place");
                    await Assert.That({|TRACEA002:capture|}.Captured).Count().IsEqualTo(2);
                    Console.WriteLine($"{place} {SpanTreeRenderer.Render({|TRACEA002:capture|})}");
                }
            }
            """,
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders").InCurrentTrace();
                    var place = capture.FindByOperationName("order.place");
                    await Assert.That(capture.Captured).Count().IsEqualTo(2);
                    Console.WriteLine($"{place} {SpanTreeRenderer.Render(capture)}");
                }
            }
            """,
            cancellationToken);

    /// <summary><c>.InCurrentTrace()</c> is appended to the <c>ForSource</c> call that creates the capture, so one edit
    /// scopes every assertion on it.</summary>
    [Test]
    public Task UnscopedCapture_IsScopedWhereItIsCreated(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new UnscopedCaptureAnalyzer(),
            new UnscopedCaptureCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders"); // the orders
                    await Assert.That({|TRACEA002:capture|}).HasSpanCount(2);
                    await Assert.That({|TRACEA002:capture|}).HasNoSpan("order.refund");
                }
            }
            """,
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var capture = SpanCapture.ForSource("Shop.Orders").InCurrentTrace(); // the orders
                    await Assert.That(capture).HasSpanCount(2);
                    await Assert.That(capture).HasNoSpan("order.refund");
                }
            }
            """,
            cancellationToken);

    /// <summary>Every capture of a document is scoped: from <c>ForSources</c> with a comment after the call, in parentheses,
    /// and in a <see langword="using"/> statement.</summary>
    [Test]
    public Task UnscopedCapture_SeveralCaptures_AreAllScoped(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new UnscopedCaptureAnalyzer(),
            new UnscopedCaptureCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using SpanCapture both = SpanCapture.ForSources("Shop.Orders", "Shop.Payments") /* both */;
                    using var orders = (SpanCapture.ForSource("Shop.Orders"));
                    await Assert.That({|TRACEA002:both|}).HasSpan("payment.charge");
                    await Assert.That({|TRACEA002:orders|}).HasSpan("order.place");
                    using (var payments = SpanCapture.ForSource("Shop.Payments"))
                    {
                        await Assert.That({|TRACEA002:payments|}).HasSpanCount(1);
                    }
                }
            }
            """,
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using SpanCapture both = SpanCapture.ForSources("Shop.Orders", "Shop.Payments").InCurrentTrace() /* both */;
                    using var orders = (SpanCapture.ForSource("Shop.Orders").InCurrentTrace());
                    await Assert.That(both).HasSpan("payment.charge");
                    await Assert.That(orders).HasSpan("order.place");
                    using (var payments = SpanCapture.ForSource("Shop.Payments").InCurrentTrace())
                    {
                        await Assert.That(payments).HasSpanCount(1);
                    }
                }
            }
            """,
            cancellationToken);

    /// <summary>A capture created inside the argument of another capture's creation is scoped too when every capture of
    /// the document is fixed at once: the inner creation first, then the outer one around the scoped inner one.</summary>
    [Test]
    public Task UnscopedCapture_CreationInsideAnotherCreation_BothAreScoped(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyFixAsync(
            new UnscopedCaptureAnalyzer(),
            new UnscopedCaptureCodeFixProvider(),
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var outer = SpanCapture.ForSource(Name(() =>
                    {
                        using var inner = SpanCapture.ForSource("Shop.Payments");
                        return {|TRACEA002:inner|}.Captured.Count > 0 ? "Shop.Orders" : "Shop.Refunds";
                    }));
                    await Assert.That({|TRACEA002:outer|}).HasSpanCount(1);
                }

                private static string Name(Func<string> name) => name();
            }
            """,
            AnalyzerHarness.Usings + """
            public class OrderTests
            {
                [Test]
                public async Task Places()
                {
                    using var outer = SpanCapture.ForSource(Name(() =>
                    {
                        using var inner = SpanCapture.ForSource("Shop.Payments").InCurrentTrace();
                        return inner.Captured.Count > 0 ? "Shop.Orders" : "Shop.Refunds";
                    })).InCurrentTrace();
                    await Assert.That(outer).HasSpanCount(1);
                }

                private static string Name(Func<string> name) => name();
            }
            """,
            cancellationToken);
}
