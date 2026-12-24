# TracingAssertions.TUnit

[![NuGet](https://img.shields.io/nuget/v/TracingAssertions.TUnit.svg)](https://www.nuget.org/packages/TracingAssertions.TUnit/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4.svg)](https://dotnet.microsoft.com/download)

> **Scope:** Test projects only. Not intended for production code.

> Part of the **[DotNetAssertions](https://dotnetassertions.dev)** family of assertion extensions for TUnit.

TUnit-native OpenTelemetry distributed-tracing (`Activity` / span) assertions for .NET tests. Fluent entry points over TUnit's `Assert.That(...)` pipeline for asserting on captured spans, and [analyzers](#analyzers) with code fixes for test code. AOT-compatible, trimmable, no runtime reflection in the assertion path.

## What ships

Span assertions on `Assert.That(span)` where `span` is a `System.Diagnostics.Activity`:

| Entry point | Behavior |
|---|---|
| `HasOperationName(name)` | Asserts the span's `OperationName` equals `name` (ordinal). |
| `HasTag(key)` | Asserts a tag `key` is present (non-null value). |
| `HasTagValue(key, value)` | Asserts the tag `key` matches `value` (compared by invariant `ToString`). |
| `HasStatus(status)` | Asserts the span's `Status` equals the given `ActivityStatusCode`. |
| `HasErrorStatus(description)` *(v0.5.0+)* | Asserts the span's `Status` is `Error` with that `StatusDescription` (ordinal). |
| `HasKind(kind)` *(v0.2.0+)* | Asserts the span's `Kind` equals the given `ActivityKind` (for example `Server` / `Client`). |
| `IsChildOf(parent)` | Asserts a single-hop parent/child relationship in the same trace (W3C or hierarchical activity IDs). |
| `IsRoot()` *(v0.2.0+)* | Asserts the span has no parent (W3C or hierarchical activity IDs). |
| `HasDurationLessThan(max)` / `HasDurationAtLeast(min)` | Asserts the stopped span's `Duration` is below `max` / at least `min` (real clock). |
| `HasChildSpan(capture, name)` / `HasChildSpanCount(capture, count)` | Asserts the capture holds a direct child with that name (awaiting it returns the child) / that many direct children. |
| `HasEvent(name)` / `HasExceptionEvent()` *(v0.2.0+)* | Asserts the span carries an `ActivityEvent` with that name / the OpenTelemetry `exception` event. |
| `SharesTraceWith(other)` | Asserts two spans share a `TraceId` (`RootId` with hierarchical IDs). |
| `HasSpan(operationName)` / `HasNoSpan(operationName)` *(HasNoSpan v0.2.0+)* (on `SpanCapture`) | Asserts the capture does / does not contain a span with that operation name; a failure shows the captured spans as a tree. |
| `HasSpanWithTag(operationName, tagKey, tagValue)` (on `SpanCapture`) | Asserts the capture contains a span with that operation name and tag value; awaiting it returns the span. |
| `HasSpanCount(int)` *(v0.2.0+)* (on `SpanCapture`) | Asserts the capture collected exactly that many spans. |

The framework-agnostic core (`TracingAssertions`) ships `SpanCapture` for collecting spans from one or more `ActivitySource`s via a raw `ActivityListener` (no OpenTelemetry SDK or NuGet runtime dependency), plus the query helpers `FindByOperationName`, `FindByOperationNameAndTag`, and `ChildrenOf`, and `SpanTreeRenderer.Render`, which prints the captured spans as an indented tree. `ForSource` and `ForSources` have overloads (v0.2.0+) that take an `ActivitySamplingResult` to capture under a chosen sampling level (the second parameter of `ForSource`, the first of `ForSources`). `ActivitySamplingResult.None` creates no activity, so nothing is captured unless another listener samples it.

## Install

```bash
dotnet add package TracingAssertions.TUnit
```

**Requirements:** TUnit 1.95.10 or later, .NET 10 or .NET 11. The framework-agnostic `TracingAssertions` core comes transitively.

## Quick start

```csharp
using System.Diagnostics;
using TracingAssertions;

using var source = new ActivitySource("MyCompany.MyService");
using var capture = SpanCapture.ForSource("MyCompany.MyService");

// Start the test's own root activity so the assertions see this test's spans only.
using var root = new Activity("test");
root.Start();

using (source.StartActivity("order.created"))
{
    // ... the code under test runs here ...
}

var span = await Assert.That(capture.ChildrenOf(root)).HasSingleItem();
await Assert.That(span).HasOperationName("order.created");
```

Create the capture before the code runs (without any listener `StartActivity` returns `null` and the span is not created), assert
after the spans stopped, and scope the capture to the test's trace with `InCurrentTrace()` (v0.5.0+; a negative or
zero-count assertion then covers that trace only, see [Parallel tests](https://github.com/JohnVerheij/TracingAssertions.TUnit#parallel-tests)), or the
assertions to a root activity the test starts (`capture.ChildrenOf(root)`): the listener is process-wide, so
tests running in parallel see each other's spans, and inside a TUnit test the code's spans have the test runner's activity as parent when
TUnit's HTML report (or another listener on TUnit's activity source) is on. `ChildrenOf`, `IsChildOf`,
`IsRoot`, and `SharesTraceWith` compare W3C activity IDs (the .NET default) and, for spans with hierarchical IDs,
the `ParentId`, `Id` and `RootId`; a hierarchical span is never related to a W3C span. The
[worked example](https://github.com/JohnVerheij/TracingAssertions.TUnit#worked-example-one-operation-two-spans)
shows the pattern; the [GitHub README](https://github.com/JohnVerheij/TracingAssertions.TUnit#readme)
has the full reference.

## Analyzers

This package ships two analyzers for test code, each with a code fix (since v0.6.0). Both are information: the IDE
shows them as suggestions, they do not appear in build output, and they do not fail a build that treats warnings as
errors, unless `dotnet_analyzer_diagnostic.severity = warning` raises them: that line makes every analyzer rule that
is enabled by default and has no more specific severity entry a warning. Set them back with
`dotnet_diagnostic.TRACEA001.severity = suggestion`, the same for `TRACEA002`: an entry for one rule takes precedence
over the blanket one. Raise a rule in `.editorconfig` to enforce it (`dotnet_diagnostic.TRACEA002.severity = warning`).

| Rule | Severity | Reports | Code fix |
|---|---|---|---|
| `TRACEA001` | Info | `HasStatus(ActivityStatusCode.Error)` and an `IsEqualTo` on the `StatusDescription` of the same span, in two adjacent statements | One `HasErrorStatus(description)` |
| `TRACEA002` | Info | A read of the whole capture (`HasSpan`, `HasNoSpan`, `HasSpanCount`, `Captured`, `FindByOperationName`, `SpanTreeRenderer.Render`) on a capture that is not scoped to the test's trace, in a test that may run in parallel | `.InCurrentTrace()` where the capture is created |

[What each rule reports, what it leaves alone, and the fix.](https://tracingassertions.dev/#analyzers)

## Family

Part of an assertion family for TUnit:

- [LogAssertions.TUnit](https://github.com/JohnVerheij/LogAssertions.TUnit)
- [SnapshotAssertions.TUnit](https://github.com/JohnVerheij/SnapshotAssertions.TUnit)
- [TimeAssertions.TUnit](https://github.com/JohnVerheij/TimeAssertions.TUnit)
- [MathAssertions.TUnit](https://github.com/JohnVerheij/MathAssertions.TUnit)
- [JsonAssertions.TUnit](https://github.com/JohnVerheij/JsonAssertions.TUnit)
- [SseAssertions.TUnit](https://github.com/JohnVerheij/SseAssertions.TUnit)
- [GrpcAssertions.TUnit](https://github.com/JohnVerheij/GrpcAssertions.TUnit)
- [MetricsAssertions.TUnit](https://github.com/JohnVerheij/MetricsAssertions.TUnit)

## License

MIT. The core `TracingAssertions` has no NuGet dependencies; this adapter depends only on TUnit and the core.
