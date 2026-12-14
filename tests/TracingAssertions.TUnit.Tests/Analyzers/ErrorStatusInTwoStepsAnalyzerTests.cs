using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TracingAssertions.Analyzers;

namespace TracingAssertions.TUnit.Tests.Analyzers;

/// <summary>Tests for <see cref="ErrorStatusInTwoStepsAnalyzer"/> (<c>TRACEA001</c>, info).</summary>
[Category("Smoke")]
[Timeout(30_000)]
internal sealed class ErrorStatusInTwoStepsAnalyzerTests
{
    /// <summary>The types the snippets assert on besides <c>Activity</c>: a holder of spans in fields and properties, and
    /// a user-defined <c>That</c>, <c>HasStatus</c> and <c>IsEqualTo</c> that are not TUnit's or TracingAssertions'.</summary>
    private const string Helpers = """
        public sealed class Holder
        {
            public static Activity StaticSpan = new("static");
            public static Activity StaticProperty => StaticSpan;
            public static string Text => "text";
            public Activity Span { get; } = new("held");
            public Holder Inner => this;
            public List<Activity> Spans { get; } = [];
        }

        public static class MyAssert
        {
            public static TUnit.Assertions.Core.IAssertionSource<Activity> That(Activity span) => Assert.That(span);
        }

        public static class MyExtensions
        {
            public static Task HasStatus(this TUnit.Assertions.Core.IAssertionSource<string> source, ActivityStatusCode status) => Task.CompletedTask;
            public static Task IsEqualTo(this TUnit.Assertions.Core.IAssertionSource<Guid> source, Guid expected) => Task.CompletedTask;
        }

        """;

    /// <summary>The pair is reported in either order, over both statements, on a local and a parameter, with <c>!</c>,
    /// <c>?.</c> and parentheses, and with explicit type arguments.</summary>
    [Test]
    public Task Pairs_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                private const string Boom = "boom";

                public async Task Local(Activity span)
                {
                    var local = span;
                    {|TRACEA001:await Assert.That(local).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(local.StatusDescription).IsEqualTo("boom");|}
                }

                public async Task Reversed(Activity span)
                {
                    {|TRACEA001:await Assert.That(span.StatusDescription).IsEqualTo(Boom);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);|}
                }

                public async Task Nullable(Activity? span)
                {
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span!.StatusDescription).IsEqualTo("boom");|}
                    {|TRACEA001:await Assert.That(span?.StatusDescription).IsEqualTo("boom");
                    await Assert.That(span!).HasStatus(ActivityStatusCode.Error);|}
                }

                public async Task TypeArguments(Activity span)
                {
                    {|TRACEA001:await Assert.That(span).HasStatus<Activity>(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");|}
                }
            }
            """], cancellationToken);

    /// <summary>The pair is reported on a field, a field of <see langword="this"/>, a property chain, a static field or
    /// property (in parentheses), in a switch section and in a lambda.</summary>
    [Test]
    public Task PairsOnMembers_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Spans
            {
                private readonly Activity _span = new("field");

                public async Task Members(Holder holder)
                {
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo("boom");|}
                    {|TRACEA001:await Assert.That(this._span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(this._span.StatusDescription).IsEqualTo("boom");|}
                    {|TRACEA001:await Assert.That(holder.Inner.Span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(holder.Inner.Span.StatusDescription).IsEqualTo("boom");|}
                    {|TRACEA001:await Assert.That(Holder.StaticSpan).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(Holder.StaticSpan.StatusDescription).IsEqualTo("boom");|}
                    {|TRACEA001:await Assert.That(Holder.StaticProperty).HasStatus(ActivityStatusCode.Error);
                    await Assert.That((Holder.StaticProperty).StatusDescription).IsEqualTo("boom");|}
                }

                public async Task Switch(Activity span, int kind)
                {
                    switch (kind)
                    {
                        case 1:
                            {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                            await Assert.That(span.StatusDescription).IsEqualTo("boom");|}
                            break;
                    }
                }

                public async Task InALambda(Activity span)
                {
                    Func<Task> check = async () =>
                    {
                        {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                        await Assert.That(span.StatusDescription).IsEqualTo("boom");|}
                    };
                    await check();
                }
            }
            """], cancellationToken);

    /// <summary>A statement is in one pair at most: of three steps in a row the first two pair, and two pairs in a row are
    /// both reported.</summary>
    [Test]
    public Task Runs_PairLeftToRight(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Three(Activity span)
                {
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");|}
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                }

                public async Task Four(Activity first, Activity second)
                {
                    {|TRACEA001:await Assert.That(first).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(first.StatusDescription).IsEqualTo("one");|}
                    {|TRACEA001:await Assert.That(second.StatusDescription).IsEqualTo("two");
                    await Assert.That(second).HasStatus(ActivityStatusCode.Error);|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: another status, a status that is not a constant, two different spans, and the same span
    /// written two ways (the spans are compared as syntax).</summary>
    [Test]
    public Task OtherStatusOrSpan_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                private readonly Activity _span = new("field");

                public async Task Ok(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Ok);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task Variable(Activity span, ActivityStatusCode status)
                {
                    await Assert.That(span).HasStatus(status);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task DifferentSpans(Activity first, Activity second)
                {
                    await Assert.That(first).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(second.StatusDescription).IsEqualTo("boom");
                }

                public async Task WrittenTwoWays()
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(this._span.StatusDescription).IsEqualTo("boom");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a statement or a comment between the two, two steps of one kind, and a chain after either
    /// assertion (<c>.And</c>, <c>.IgnoringCase()</c>, <c>.Because(...)</c>).</summary>
    [Test]
    public Task NotAdjacentOrChained_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task StatementBetween(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.DisplayName).IsEqualTo("work");
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task TrailingComment(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error); // the status
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task CommentLine(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    // the description
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task SameKind(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                }

                public async Task ChainedStatus(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error).And.HasTag("order.id");
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task ChainedDescription(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("BOOM").IgnoringCase();
                }

                public async Task Because(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom").Because("the order failed");
                }
            }
            """], cancellationToken);

    /// <summary>White space and line breaks inside the two statements do not keep them apart.</summary>
    [Test]
    public Task StatementsOverSeveralLines_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task MultiLine(Activity span)
                {
                    {|TRACEA001:await Assert.That(span)
                        .HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription)
                        .IsEqualTo("boom");|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a comment or a directive inside either statement, which the merged statement would lose: in
    /// the argument list of <c>HasStatus</c>, on a line of its own inside the second statement, after the
    /// <see langword="await"/> of the first, and an <c>#if</c> around the expected description, closed inside the
    /// statement.</summary>
    [Test]
    public Task CommentsOrDirectivesInsideTheStatements_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task InTheStatus(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error /* set by the gateway */);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task LineInTheDescription(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription)
                        // the gateway's text
                        .IsEqualTo("boom");
                }

                public async Task AfterTheAwait(Activity span)
                {
                    await /* the status */ Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task Directive(Activity span)
                {
                    await Assert.That(span.StatusDescription).IsEqualTo(
            #if DEBUG
                        "debug"
            #else
                        "boom"
            #endif
                        );
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                }
            }
            """], cancellationToken);

    /// <summary>Reported: a description known not to be <see langword="null"/>: a constant (also with nullable reference
    /// types off), a local or a parameter of a method that is not a test whose flow state is not-null, and a parameter
    /// of a test that every <c>[Arguments]</c> of the test gives a string, at its position.</summary>
    [Test]
    public Task DescriptionsKnownNotNull_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            #nullable disable
            public class Disabled
            {
                private readonly Activity _span = new("work");

                public async Task Constant()
                {
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo("boom");|}
                }

                [Test]
                [Arguments("boom")]
                public async Task Row(string expected)
                {
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);|}
                }
            }
            #nullable restore

            public class DataDriven
            {
                private readonly Activity _span = new("work");

                [Test]
                [Arguments("boom")]
                [Arguments("Payment declined")]
                public async Task Rows(string expected)
                {
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);|}
                }

                [Test]
                [Arguments("order.place", "boom")]
                public async Task Second(string name, string expected)
                {
                    await Assert.That(_span.OperationName).IsEqualTo(name);
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected!);|}
                }

                public async Task Helper(string text)
                {
                    var local = "boom";
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(text);|}
                    {|TRACEA001:await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(local);|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a description that may be <see langword="null"/>, which would pass <c>IsEqualTo</c> on a span
    /// without a description and throw in <c>HasErrorStatus</c>: a <see langword="null"/> constant, and a local or a
    /// parameter with nullable reference types off.</summary>
    [Test]
    public Task DescriptionsThatMayBeNull_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            #nullable disable
            public class Disabled
            {
                public async Task Local(Activity span)
                {
                    string expected = null;
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(expected);
                }

                public async Task Parameter(Activity span, string expected)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(expected);
                }
            }
            #nullable restore

            public class Spans
            {
                public async Task NullConstant(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo((string?)null);
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a parameter of a test whose rows may give it <see langword="null"/> or something else than a
    /// string: <c>[Arguments(null)]</c>, a row with <see langword="null"/> or a number at its position, and a row with too
    /// few values. Its declared type proves nothing.</summary>
    [Test]
    public Task TestParametersWithANullRow_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class DataDriven
            {
                private readonly Activity _span = new("work");

                [Test]
                [Arguments(null)]
                public async Task NullRow(string expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                [Arguments("boom")]
                [Arguments((string?)null)]
                public async Task OneNullRow(string expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                [Arguments("order.place", null)]
                public async Task NullAtItsPosition(string name, string expected)
                {
                    await Assert.That(_span.OperationName).IsEqualTo(name);
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                [Arguments(42)]
                public async Task Number(string expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                [Arguments()]
                public async Task TooFew(string expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a parameter of a test whose data sources cannot be read (another data source than
    /// <c>[Arguments]</c>, or none), and a <c>string?</c> parameter, which the merged call would warn about.</summary>
    [Test]
    public Task TestParametersWithOtherSources_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class DataDriven
            {
                private readonly Activity _span = new("work");

                [Test]
                [Arguments("boom")]
                [MethodDataSource(nameof(Descriptions))]
                public async Task OtherSource(string expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                public async Task NoSource(string expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                [Arguments("boom")]
                public async Task MaybeNull(string? expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                public static IEnumerable<string> Descriptions() => ["boom"];
            }
            """], cancellationToken);

    /// <summary>An <c>[Arguments]</c> that does not compile is read without an exception and proves nothing.</summary>
    [Test]
    public async Task ArgumentsThatDoNotCompile_ProveNothing(CancellationToken cancellationToken)
    {
        var (errors, diagnostics, exceptions) = await AnalyzerHarness.AnalyzeAsync(new ErrorStatusInTwoStepsAnalyzer(), AnalyzerHarness.Usings + """
            public class DataDriven
            {
                private readonly Activity _span = new("work");

                [Test]
                [Arguments(Missing)]
                public async Task Broken(string expected)
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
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

    /// <summary>Left alone: an expected description that is not a single positional string known not to be
    /// <see langword="null"/>, a value other than <c>StatusDescription</c>, and a span that reading twice could change
    /// (a call, an indexer, an element).</summary>
    [Test]
    public Task OtherValues_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Spans
            {
                public async Task Expected(Activity span, string? maybe)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(maybe);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(null);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom", StringComparison.Ordinal);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(expected: "boom");
                }

                public async Task OtherValue(Activity span, string text)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.DisplayName).IsEqualTo("boom");
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(text).IsEqualTo("boom");
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(Holder.Text).IsEqualTo("boom");
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span?.DisplayName).IsEqualTo("boom");
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span?.ToString()).IsEqualTo("boom");
                }

                public async Task Unstable(SpanCapture capture, Holder holder, Activity[] spans)
                {
                    await Assert.That(capture.FindByOperationName("work")).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(capture.FindByOperationName("work")!.StatusDescription).IsEqualTo("boom");
                    await Assert.That(holder.Spans[0]).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(holder.Spans[0].StatusDescription).IsEqualTo("boom");
                    await Assert.That(spans[0]).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(spans[0].StatusDescription).IsEqualTo("boom");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: statements that are not an awaited assertion of the two kinds, a <c>HasStatus</c> or
    /// <c>IsEqualTo</c> that is not TracingAssertions' or TUnit's, a <c>That</c> that is not TUnit's, and an assertion
    /// source held in a local.</summary>
    [Test]
    public Task OtherStatements_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Spans
            {
                public async Task Statements(Activity span, Guid id)
                {
                    var count = 1;
                    Console.WriteLine(count);
                    await Task.CompletedTask;
                    await Local();
                    await Assert.That(span).IsNotNull();
                    await Assert.That("text").HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                    await Assert.That(id).IsEqualTo(Guid.Empty);
                    await MyAssert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                    var source = Assert.That(span);
                    await source.HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");

                    static Task Local() => Task.CompletedTask;
                }
            }
            """], cancellationToken);

    /// <summary>The message names the span, and the additional locations are the two statements, the name
    /// <c>HasStatus</c> and the two argument lists, the status statement first in either order.</summary>
    [Test]
    public async Task Diagnostic_NamesTheSpan_AndPointsAtTheNodesOfTheFix(CancellationToken cancellationToken)
    {
        var source = AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Reversed(Activity span)
                {
                    await Assert.That(span!.StatusDescription).IsEqualTo("boom");
                    await Assert.That((span)).HasStatus(ActivityStatusCode.Error);
                }
            }
            """;

        var diagnostic = (await AnalyzerHarness.DiagnosticsAsync(new ErrorStatusInTwoStepsAnalyzer(), source, cancellationToken)).Single();
        var text = diagnostic.Location.SourceTree!.ToString();

        using (Assert.Multiple())
        {
            await Assert.That(diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture))
                .IsEqualTo("The Error status of 'span' and its description are asserted in two statements: assert both with HasErrorStatus");
            await Assert.That(string.Join(" | ", diagnostic.AdditionalLocations.Select(location => text.Substring(location.SourceSpan.Start, location.SourceSpan.Length))))
                .IsEqualTo("await Assert.That((span)).HasStatus(ActivityStatusCode.Error); | await Assert.That(span!.StatusDescription).IsEqualTo(\"boom\"); | HasStatus | (ActivityStatusCode.Error) | (\"boom\")");
            await Assert.That(text.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)).StartsWith("await Assert.That(span!.StatusDescription)", System.StringComparison.Ordinal);
        }
    }

    /// <summary>Code that does not compile, such as an unknown status or span, is analyzed without an exception and
    /// without a diagnostic.</summary>
    [Test]
    public async Task CodeThatDoesNotCompile_IsLeftAlone(CancellationToken cancellationToken)
    {
        var (errors, diagnostics, exceptions) = await AnalyzerHarness.AnalyzeAsync(new ErrorStatusInTwoStepsAnalyzer(), AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Broken(Activity span)
                {
                    await Assert.That(span).HasStatus(Missing);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                    await Assert.That(missing).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(missing.StatusDescription).IsEqualTo("boom");
                    await Assert.That(span).HasStatus();
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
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
            new ErrorStatusInTwoStepsAnalyzer(),
            ["""
            using System.Diagnostics;
            public class Spans
            {
                public void Check(Activity span) { _ = span.Status; _ = span.StatusDescription; }
            }
            """],
            AnalyzerHarness.WithoutTestLibraries,
            cancellationToken);

    /// <summary>A type of another assembly named like the generated <c>SpanAssertions</c> does not hide TracingAssertions'
    /// own.</summary>
    [Test]
    public Task AnotherSpanAssertionsType_DoesNotHideTheRule(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            namespace TUnit.Assertions.Extensions
            {
                public static class SpanAssertions
                {
                }
            }

            public class Spans
            {
                public async Task Check(Activity span)
                {
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");|}
                }
            }
            """], cancellationToken);
}
