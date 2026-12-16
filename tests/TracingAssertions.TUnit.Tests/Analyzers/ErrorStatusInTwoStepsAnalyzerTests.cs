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
    /// <summary>The types the snippets assert on besides <c>Activity</c>: a holder of spans and texts in fields and
    /// properties, and a user-defined <c>That</c>, <c>HasStatus</c> and <c>IsEqualTo</c> that are not TUnit's or
    /// TracingAssertions'.</summary>
    private const string Helpers = """
        public sealed class Holder
        {
            public const string ConstantText = "constant";
            public static readonly string ReadOnlyText = "read-only";
            public static readonly Holder Shared = new();
            public static Activity StaticSpan = new("static");
            public static Activity StaticProperty => StaticSpan;
            public static string Text => "text";
            public string Field = "field";
            public Holder? Next;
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

    /// <summary>Reported: an expected description that reads no property: a constant (a constant field of a type, a
    /// constant expression), a local, a parameter, and an instance field of <see langword="this"/>, of a local, of a
    /// parameter and of another field.</summary>
    [Test]
    public Task DescriptionsReadFromFields_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Spans
            {
                private const string Prefix = "Payment ";
                private readonly string _reason = "Payment declined";

                public async Task Constants(Activity span)
                {
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(Holder.ConstantText);|}
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(Prefix + "declined");|}
                }

                public async Task Variables(Activity span, string text)
                {
                    var local = "boom";
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(local);|}
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(text);|}
                }

                public async Task Fields(Activity span, Holder holder)
                {
                    var other = holder;
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(_reason);|}
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(this._reason);|}
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(other.Field);|}
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(holder.Field);|}
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(holder.Next!.Field);|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a span read through a user-defined conversion, or through one from <see langword="dynamic"/>,
    /// which can call one. The two statements make the call twice and can assert two spans, the merged statement makes it
    /// once. A reference cast calls nothing, so a span read through one is reported.</summary>
    [Test]
    public Task SpansReadThroughAConversionOperator_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public sealed class Work
            {
                public static explicit operator Holder(Work work) => new();
            }

            public class Spans
            {
                public async Task Test(Work work, object held, dynamic late)
                {
                    await Assert.That(((Holder)late).Span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(((Holder)late).Span.StatusDescription).IsEqualTo("boom");
                    await Assert.That(((Holder)work).Span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(((Holder)work).Span.StatusDescription).IsEqualTo("boom");
                    {|TRACEA001:await Assert.That(((Holder)held).Span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(((Holder)held).Span.StatusDescription).IsEqualTo("boom");|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a pair where the merged statement would call another <c>HasErrorStatus</c>, one the project
    /// declares in an enclosing namespace, which C# picks before the one of TracingAssertions.TUnit, so the merged
    /// statement would check something else or nothing.</summary>
    [Test]
    public Task OwnHasErrorStatus_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            namespace Own
            {
                public static class OwnAssertions
                {
                    public static Task HasErrorStatus(this TUnit.Assertions.Core.IAssertionSource<Activity> source, string description)
                        => Task.CompletedTask;
                }

                public class Spans
                {
                    public async Task Test(Activity span)
                    {
                        await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                        await Assert.That(span.StatusDescription).IsEqualTo("boom");
                    }
                }
            }
            """], cancellationToken);

    /// <summary>The type argument of a <c>HasStatus</c> call stays in the merged statement, so it counts for the method
    /// that statement calls: an own <c>HasErrorStatus</c> whose type argument C# cannot infer fits only a call that gives
    /// one, so a pair with a type argument is left alone and one without is reported. Without such a method, a pair with
    /// a type argument is reported.</summary>
    [Test]
    public Task TypeArgumentOfHasStatus_CountsForTheMergedCall(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            namespace Own
            {
                public static class OwnAssertions
                {
                    public static Task HasErrorStatus<T>(this TUnit.Assertions.Core.IAssertionSource<Activity> source, string description)
                        => Task.CompletedTask;
                }

                public class Spans
                {
                    public async Task Test(Activity span)
                    {
                        await Assert.That(span).HasStatus<Activity>(ActivityStatusCode.Error);
                        await Assert.That(span.StatusDescription).IsEqualTo("boom");
                        span.Stop();
                        {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                        await Assert.That(span.StatusDescription).IsEqualTo("boom");|}
                    }
                }
            }

            public class Plain
            {
                public async Task Test(Activity span)
                {
                    {|TRACEA001:await Assert.That(span).HasStatus<Activity>(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a description marked with <c>!</c> that nullable analysis does not know to be not
    /// <see langword="null"/> without it. The <c>!</c> only silences the compiler: <c>IsEqualTo</c> passes with the
    /// <see langword="null"/> on a span without a description, and <c>HasErrorStatus</c> throws. A <c>!</c> on a value that
    /// is known not to be <see langword="null"/> changes nothing.</summary>
    [Test]
    public Task DescriptionsMarkedNotNull_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                private readonly string? _maybe;

                public async Task Test(Activity span, string? text, string known)
                {
                    string? expected = null;
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(expected!);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo((text!));
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(((_maybe!)));
                    {|TRACEA001:await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(known!);|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a pair where the merged statement would not compile, because a namespace the file imports
    /// declares a <c>HasErrorStatus</c> that fits as well as the one of TracingAssertions.TUnit.</summary>
    [Test]
    public Task AmbiguousHasErrorStatus_IsLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            using Other;

            namespace Other
            {
                public static class OtherAssertions
                {
                    public static Task HasErrorStatus<T>(this TUnit.Assertions.Core.IAssertionSource<T> source, string description, string? text = null)
                        where T : Activity
                        => Task.CompletedTask;
                }
            }

            public class Spans
            {
                public async Task Test(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: an expected description that reads a static field that is not a constant. Its first read can
    /// run the static constructor or the field initializers of its type. <c>HasErrorStatus</c> evaluates the description
    /// before it checks the status, so one that changes the span, such as one that resets its status, would turn a
    /// passing pair into a failing assertion. Also a static field of the test class, one of the framework, and an
    /// instance field of the object in a static field.</summary>
    [Test]
    public Task DescriptionsThatReadAStaticField_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public class Spans
            {
                private static readonly Activity _span = new("work");
                private static readonly string _reason = "Payment declined";

                private static class Expected
                {
                    public static readonly string Value;

                    static Expected()
                    {
                        _span.SetStatus(ActivityStatusCode.Ok);
                        Value = "boom";
                    }
                }

                public async Task StaticConstructorResetsTheStatus()
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(Expected.Value);
                }

                public async Task StaticFields(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(Holder.ReadOnlyText);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(_reason);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(string.Empty);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(Holder.Shared.Field);
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: an expected description that reads a property. <c>HasErrorStatus</c> evaluates the
    /// description before it checks the status, where the two statements evaluate it after the first check, so a getter
    /// that changes the span, such as one that resets its status, would turn a passing pair into a failing assertion.
    /// Also a static property, a property of a parameter, of a local and of the span itself, a field read through a
    /// property, and a cast, which can run a conversion operator.</summary>
    [Test]
    public Task DescriptionsThatReadAProperty_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + Helpers + """
            public sealed class Reason
            {
                public static explicit operator string(Reason reason) => "boom";
                public static explicit operator Holder(Reason reason) => new();
            }

            public class Spans
            {
                private readonly Activity _span = new("work");

                private string Expected
                {
                    get
                    {
                        _span.SetStatus(ActivityStatusCode.Ok);
                        return "boom";
                    }
                }

                public async Task GetterResetsTheStatus()
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(Expected);
                }

                public async Task Properties(Activity span, Holder holder)
                {
                    var local = span;
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(Holder.Text);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(holder.Span.DisplayName);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(local.DisplayName);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(span.DisplayName);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(holder.Inner.Field);
                }

                public async Task Casts(Activity span, Reason reason, object text)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo((string)reason);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(((Holder)reason).Field);
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo((string)text);
                }
            }
            """], cancellationToken);

    /// <summary>Reported: a span read from a property, <c>Activity.Current</c> or a property of <see langword="this"/>,
    /// with a description that reads no property. A property used as the span is taken to return the same span when
    /// read twice: the two statements read it twice, the merged statement once.</summary>
    [Test]
    public Task SpansReadFromProperties_AreInfo(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                private const string Boom = "boom";

                private Activity Work { get; } = new("work");

                public async Task Current()
                {
                    {|TRACEA001:await Assert.That(Activity.Current).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(Activity.Current!.StatusDescription).IsEqualTo("boom");|}
                    {|TRACEA001:await Assert.That(Activity.Current?.StatusDescription).IsEqualTo(Boom);
                    await Assert.That(Activity.Current).HasStatus(ActivityStatusCode.Error);|}
                }

                public async Task OfThis()
                {
                    {|TRACEA001:await Assert.That(Work).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(Work.StatusDescription).IsEqualTo(Boom);|}
                    {|TRACEA001:await Assert.That(this.Work).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(this.Work.StatusDescription).IsEqualTo("boom");|}
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: an expected description that is computed, not read: a call, an <see langword="await"/>, and
    /// an interpolated string or a concatenation that is not a constant. The single assertion computes it before it
    /// checks the status and reads the description, so a call that changes the span, such as one that resets its status,
    /// would turn a passing pair into a failing assertion.</summary>
    [Test]
    public Task ComputedDescriptions_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Call(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo(Reset(span));
                }

                public async Task Awaited(Activity span)
                {
                    await Assert.That(span.StatusDescription).IsEqualTo(await DescribeAsync());
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                }

                public async Task Interpolated(Activity span, int id)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo($"Order {id} failed");
                }

                public async Task Concatenated(Activity span, string reason)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("Payment " + reason);
                }

                private static string Reset(Activity span)
                {
                    span.SetStatus(ActivityStatusCode.Ok);
                    return "boom";
                }

                private static Task<string> DescribeAsync() => Task.FromResult("boom");
            }
            """], cancellationToken);

    /// <summary>Left alone: an <c>Assert.That</c> or a <c>HasStatus</c> with a second argument, the text the failure
    /// message shows for the value, in either statement.</summary>
    [Test]
    public Task ExplicitExpressionTexts_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task SpanText(Activity span)
                {
                    await Assert.That(span, "the order span").HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }

                public async Task DescriptionText(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span.StatusDescription, "the reason").IsEqualTo("boom");
                }

                public async Task StatusText(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error, "an error");
                    await Assert.That(span.StatusDescription).IsEqualTo("boom");
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: the description of another span reached through a conditional access on the span, such as
    /// its parent's: <c>span?.Parent!.StatusDescription</c> is not the description of <c>span</c>.</summary>
    [Test]
    public Task DescriptionsOfARelatedSpan_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Spans
            {
                public async Task Parent(Activity span)
                {
                    await Assert.That(span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(span?.Parent!.StatusDescription).IsEqualTo("parent failed");
                }

                public async Task GrandParent(Activity outer)
                {
                    await Assert.That(outer?.Parent!.Parent!.StatusDescription).IsEqualTo("grandparent failed");
                    await Assert.That(outer).HasStatus(ActivityStatusCode.Error);
                }
            }
            """], cancellationToken);

    /// <summary>Left alone: a parameter of a test that the test writes (in a branch, in a lambda, or through
    /// <see langword="ref"/>), so its <c>[Arguments]</c> no longer tell what it holds; with nullable reference types off
    /// the flow state does not tell either.</summary>
    [Test]
    public Task TestParametersWrittenInTheTest_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            #nullable disable
            public class Written
            {
                private readonly Activity _span = new("work");

                [Test]
                [Arguments("Payment declined")]
                public async Task Reassigned(string expected)
                {
                    if (Environment.GetEnvironmentVariable("NO_DESCRIPTION") is not null)
                    {
                        expected = null;
                    }

                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                [Arguments("Payment declined")]
                public async Task InALambda(string expected)
                {
                    Action clear = () => expected = null;
                    clear();
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                [Test]
                [Arguments("Payment declined")]
                public async Task ByReference(string expected)
                {
                    Clear(ref expected);
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                }

                private static void Clear(ref string text) => text = null;
            }
            #nullable restore
            """], cancellationToken);

    /// <summary>Left alone: a parameter of a test without a block body, and of a local function marked as a test, which
    /// the analyzer does not look into for writes.</summary>
    [Test]
    public Task TestParametersOfTestsWithoutABlockBody_AreLeftAlone(CancellationToken cancellationToken)
        => AnalyzerHarness.VerifyAsync(new ErrorStatusInTwoStepsAnalyzer(), [AnalyzerHarness.Usings + """
            public class Bodies
            {
                private readonly Activity _span = new("work");

                [Test]
                [Arguments("Payment declined")]
                public Task ExpressionBody(string expected) => Check(async () =>
                {
                    await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                    await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                });

                public async Task Outer()
                {
                    await Local("boom");

                    [Test]
                    [Arguments("Payment declined")]
                    async Task Local(string expected)
                    {
                        await Assert.That(_span).HasStatus(ActivityStatusCode.Error);
                        await Assert.That(_span.StatusDescription).IsEqualTo(expected);
                    }
                }

                private static Task Check(Func<Task> check) => check();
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
