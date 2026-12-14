using Microsoft.CodeAnalysis;

namespace TracingAssertions.Analyzers;

/// <summary>The diagnostics the analyzers report. Their IDs are listed in AnalyzerReleases.Shipped.md.</summary>
internal static class TracingDiagnostics
{
    /// <summary>The ID of <see cref="ErrorStatusInTwoSteps"/>, which its code fix names.</summary>
    internal const string ErrorStatusInTwoStepsId = "TRACEA001";

    /// <summary>The ID of <see cref="UnscopedCapture"/>, which its code fix names.</summary>
    internal const string UnscopedCaptureId = "TRACEA002";

    /// <summary>The category of every diagnostic.</summary>
    private const string Category = "TracingAssertions";

    /// <summary>The address of the README section of a rule, without the rule's anchor.</summary>
    private const string HelpLinkBase = "https://tracingassertions.dev/#";

    /// <summary><c>HasStatus(ActivityStatusCode.Error)</c> and an <c>IsEqualTo</c> on the <c>StatusDescription</c> of the
    /// same span in two adjacent statements.</summary>
    internal static readonly DiagnosticDescriptor ErrorStatusInTwoSteps = new(
        id: ErrorStatusInTwoStepsId,
        title: "Error status checked in two steps",
        messageFormat: "The Error status of '{0}' and its description are asserted in two statements: assert both with HasErrorStatus",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "HasErrorStatus(description) asserts the status Error and the status description in one statement, and its failure names the status and the description the span had. HasStatus(ActivityStatusCode.Error) next to an IsEqualTo on StatusDescription asserts the same in two steps.",
        helpLinkUri: HelpLinkBase + "tracea001");

    /// <summary>A read of the whole capture (<c>HasSpan</c>, <c>HasNoSpan</c>, <c>HasSpanCount</c>, <c>Captured</c>,
    /// <c>FindByOperationName</c> or <c>SpanTreeRenderer.Render</c>) on a capture that is not scoped to the test's trace,
    /// in a test that TUnit may run in parallel with other tests.</summary>
    internal static readonly DiagnosticDescriptor UnscopedCapture = new(
        id: UnscopedCaptureId,
        title: "Whole capture read in a test that may run in parallel",
        messageFormat: "The capture '{0}' is not scoped to the test's trace, so this read of the whole capture also sees the spans that tests running in parallel emit on its sources: create it with InCurrentTrace()",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "A SpanCapture listens process-wide: until it is scoped, it collects the spans of every trace on its sources, those of tests running at the same time included, so HasSpan, HasNoSpan, HasSpanCount, Captured, FindByOperationName and SpanTreeRenderer.Render over the whole capture can pass, fail or return a span because of another test. InCurrentTrace() keeps only the spans of the current trace: the trace of the activity that is current when it is called (inside a TUnit test, the test's own while TUnit's HTML report is on), or of a root activity that the capture starts when none is. The analyzer cannot see whether other tests emit on the same sources, or whether the test works outside its own trace on purpose, so the rule is information.",
        helpLinkUri: HelpLinkBase + "tracea002");
}
