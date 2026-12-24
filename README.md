# TracingAssertions.TUnit

[![CI](https://github.com/JohnVerheij/TracingAssertions.TUnit/actions/workflows/ci.yml/badge.svg)](https://github.com/JohnVerheij/TracingAssertions.TUnit/actions/workflows/ci.yml)
[![CodeQL](https://github.com/JohnVerheij/TracingAssertions.TUnit/actions/workflows/codeql.yml/badge.svg)](https://github.com/JohnVerheij/TracingAssertions.TUnit/actions/workflows/codeql.yml)
[![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/JohnVerheij/TracingAssertions.TUnit/badge)](https://scorecard.dev/viewer/?uri=github.com/JohnVerheij/TracingAssertions.TUnit)
[![OpenSSF Best Practices](https://www.bestpractices.dev/projects/16145/badge)](https://www.bestpractices.dev/projects/16145)
[![codecov](https://codecov.io/gh/JohnVerheij/TracingAssertions.TUnit/branch/main/graph/badge.svg)](https://codecov.io/gh/JohnVerheij/TracingAssertions.TUnit)
[![NuGet](https://img.shields.io/nuget/v/TracingAssertions.TUnit.svg)](https://www.nuget.org/packages/TracingAssertions.TUnit/)
[![Downloads](https://img.shields.io/nuget/dt/TracingAssertions.TUnit.svg)](https://www.nuget.org/packages/TracingAssertions.TUnit/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4.svg)](https://dotnet.microsoft.com/download)

TUnit-native OpenTelemetry distributed-tracing assertions for .NET tests. Fluent entry points over TUnit's `Assert.That(...)` pipeline for asserting on `System.Diagnostics.Activity` spans, with a framework-agnostic core (`TracingAssertions`). AOT-compatible, trimmable, no runtime reflection in the assertion path. No OpenTelemetry SDK: the core has no NuGet dependencies, and the adapter depends only on TUnit and the core. Capture is a raw `ActivityListener` over an `ActivitySource`.

> **Scope:** Test projects only. Not intended for production code.

> Part of the **[DotNetAssertions](https://dotnetassertions.dev)** family of assertion extensions for TUnit.

---

## Table of contents

- [Why this package](#why-this-package)
- [Install](#install)
- [Package layout](#package-layout)
- [Namespaces](#namespaces)
- [Quick start](#quick-start)
- [Worked example: one operation, two spans](#worked-example-one-operation-two-spans)
- [Parallel tests](#parallel-tests)
- [Root spans and the test runner](#root-spans-and-the-test-runner)
- [Finding a span](#finding-a-span)
- [Child spans](#child-spans)
- [Rendering the spans as a tree](#rendering-the-spans-as-a-tree)
- [Durations](#durations)
- [Entry points](#entry-points)
- [Failure diagnostics](#failure-diagnostics)
- [Analyzers](#analyzers)
- [Compared with other ways to test spans](#compared-with-other-ways-to-test-spans)
- [Design notes](#design-notes)
- [Stability intent (pre-1.0)](#stability-intent-pre-10)
- [Roadmap](#roadmap)
- [Family compatibility](#family-compatibility)
- [Pair with](#pair-with)
- [Contributing](#contributing)
- [License](#license)

## Why this package

OpenTelemetry tracing turns up in test code whenever production emits spans: a test wants to assert
"the pipeline started a span named `order.pipeline`", "it carried `process.id = 0`", "the child span
shares the parent's trace". The BCL gives you the raw machinery (`ActivitySource`, `Activity`,
`ActivityListener`), but asserting on it is manual: wire up a listener, collect stopped activities
into a bag, then hand-roll the find-and-compare against `Assert`. Every project that does this
re-invents the same capture-and-query helper.

`TracingAssertions.TUnit` absorbs that boilerplate into a reusable capture type and a fluent assertion
surface:

- A disposable, per-test `SpanCapture` that starts a raw `ActivityListener`
  (`AllDataAndRecorded` by default) over an `ActivitySource` and collects the stopped spans.
- TUnit `Assert.That(span).HasOperationName(...)` assertions, source-generated via
  `[GenerateAssertion]`.
- A span lookup that fails with the captured spans and hands back the span, child-span and duration
  assertions, and a renderer that prints the captured spans as a tree.
- Analyzers with code fixes for test code: an error status checked in two steps, and a whole capture
  asserted in a test that may run in parallel.

The framework-agnostic `TracingAssertions` core ships separately so non-TUnit consumers can reuse the capture.

## Install

```bash
# TUnit consumers install the adapter; the core is pulled transitively:
dotnet add package TracingAssertions.TUnit

# Framework-agnostic consumers (rare in test projects) can pull the core directly:
dotnet add package TracingAssertions
```

**Requirements:** TUnit 1.95.10 or later, .NET 10 or .NET 11. AOT-compatible, trimmable.

## Package layout

| Package | Purpose | Depends on |
|---|---|---|
| [`TracingAssertions`](https://www.nuget.org/packages/TracingAssertions/) | Framework-agnostic core: the `SpanCapture` listener-backed capture type and the `SpanTreeRenderer` | BCL only |
| [`TracingAssertions.TUnit`](https://www.nuget.org/packages/TracingAssertions.TUnit/) | TUnit adapter: fluent `Assert.That(span)` and `Assert.That(capture)` assertions, and the [analyzers](#analyzers) with their code fixes | `TracingAssertions` + `TUnit.Assertions` + `TUnit.Core` |

Install `TracingAssertions.TUnit` for TUnit test projects; `TracingAssertions` comes transitively.
Adapters for other test frameworks (NUnit, xUnit, MSTest) are not planned; the family targets TUnit.

## Namespaces

| Type / member | Namespace | Auto-imported? |
|---|---|---|
| Fluent entry points (`HasOperationName`, `IsChildOf`, `HasSpan`, ...) | `TUnit.Assertions.Extensions` | Yes (TUnit auto-imports) |
| Core type (`SpanCapture`) | `TracingAssertions` | No - needs `using TracingAssertions;` |

A `GlobalUsings.cs` in your test project:

```csharp
global using TracingAssertions;
```

makes the core namespace available everywhere. The fluent entry points are auto-imported via
`TUnit.Assertions.Extensions`, so they need no `using` of their own.

## Quick start

```csharp
using System.Diagnostics;
using TracingAssertions;

// The code under test emits spans on an ActivitySource:
using var source = new ActivitySource("MyCompany.MyService");

// Capture spans from that source for the duration of a test.
using var capture = SpanCapture.ForSource("MyCompany.MyService");

// Start the test's own root activity so the assertions see this test's spans only.
using var root = new Activity("test");
root.Start();

using (source.StartActivity("order.pipeline"))
{
    // ... run the code under test; the span stops at the end of this scope ...
}

var span = await Assert.That(capture.ChildrenOf(root)).HasSingleItem();
await Assert.That(span).HasOperationName("order.pipeline");
```

`SpanCapture.ForSource` starts a raw `ActivityListener` that samples `AllDataAndRecorded` by default and
collects every stopped `Activity` from the named source (once scoped with `InCurrentTrace()`, those of one trace;
see [Parallel tests](#parallel-tests)). Create one per test with `using`;
disposing it detaches the listener. Querying `ChildrenOf(root)` instead of the whole capture keeps the
test from passing on another parallel test's span (see [Parallel tests](#parallel-tests)).

## Worked example: one operation, two spans

The code under test handles one request: a `Server` span for the operation, with a `Client` child
span for the database write.

```csharp
using System.Diagnostics;

public static class OrderService
{
    private static readonly ActivitySource Source = new("Shop.Orders");

    public static void Place(int orderId)
    {
        using var place = Source.StartActivity("order.place", ActivityKind.Server);
        place?.SetTag("order.id", orderId);

        using (Source.StartActivity("order.persist", ActivityKind.Client))
        {
            // ... write the order ...
        }

        place?.SetStatus(ActivityStatusCode.Ok);
    }
}
```

The test starts its own root activity, runs the code under it, and walks the tree from there: the
operation is the root's only child, and the database write is the operation's only child.

```csharp
using System.Diagnostics;

[Test]
public async Task Place_TracesTheOperationWithAChildSpanForTheWrite()
{
    using var capture = SpanCapture.ForSource("Shop.Orders");
    using var root = new Activity("test");
    root.Start();

    OrderService.Place(orderId: 42);

    var place = await Assert.That(capture.ChildrenOf(root)).HasSingleItem();
    await Assert.That(place).HasOperationName("order.place")
        .And.HasKind(ActivityKind.Server)
        .And.HasTagValue("order.id", 42)
        .And.HasStatus(ActivityStatusCode.Ok);

    var persist = await Assert.That(capture.ChildrenOf(place)).HasSingleItem();
    await Assert.That(persist).HasOperationName("order.persist")
        .And.HasKind(ActivityKind.Client);
}
```

Three rules for every tracing test:

- **Create the capture before the code runs.** Without any listener, `StartActivity` returns
  `null` and the span is not created; the capture only collects spans that stop while it is attached.
- **Assert after the spans stopped.** The capture collects a span when it stops; a span that is still
  open is not in `Captured` yet.
- **Keep to this test's spans.** Scope the capture with `InCurrentTrace()` *(v0.5.0+)*, or start the
  test's own root: `new Activity(...)` needs no listener, and while it is `Activity.Current`, the spans
  the code starts become its children. `ChildrenOf(root)` then returns this test's spans only, whatever
  runs in parallel and whatever activity the test runner has open (the next two sections).

## Parallel tests

The `ActivityListener` behind a capture is process-wide: while the capture is active, it also collects
the spans that other tests emit on the same source. *(v0.5.0+)* Scope the capture to the test's trace with
`InCurrentTrace()`, and it keeps this test's spans only:

```csharp
using var capture = SpanCapture.ForSource("Shop.Orders").InCurrentTrace();

OrderService.Place(42);

// Whole-capture assertions are safe in parallel when each test has its own trace: another test's orders are in
// another trace. A negative check covers this trace only, so pair it with a positive one on the same flow.
await Assert.That(capture).HasSpanCount(2); // order.place and its child order.persist
await Assert.That(capture).HasNoSpan("order.refund");
```

- **The trace is the test's.** Inside a TUnit test, `Activity.Current` is the test's own activity while TUnit's
  HTML report is on (the default), and every test has its own trace. `InCurrentTrace()` keeps the spans of that
  trace. With no current activity (the report off, no other listener), the capture starts a root,
  `TracingAssertions.CurrentTrace`, that the test's spans become children of until the capture is disposed.
- **What is in the trace:** spans the code starts in the test's execution context: inline, after an `await`, in
  `Task.Run`, `Parallel.ForEachAsync` or a timer started in the test, and the server spans of a request from
  TUnit's `TestWebApplicationFactory`, which sends the trace along.
- **What is not:** work queued without the execution context (`ThreadPool.UnsafeQueueUserWorkItem`, a thread
  started under `ExecutionContext.SuppressFlow()`), the background spans of a host or service started before the
  test, a consumer that starts a new root for a message, a request through a client that does not send the
  trace (Microsoft's `WebApplicationFactory` client), and a span started after the test sets `Activity.Current = null`
  (see [Root spans and the test runner](#root-spans-and-the-test-runner)): it begins a new trace.
- **A negative or zero-count assertion covers the trace only:** `HasNoSpan` and `HasSpanCount(0)` pass when the
  span went to another trace (work queued without the execution context, a client that does not send the trace),
  and a failure note is written only on a failure. Pair them with a positive assertion on the same flow, such as
  `HasSpan("order.place")`. Each test needs its own trace. With the report on, TUnit starts one for every test;
  with the report off, an activity started in a class or assembly hook and kept current puts the tests that share
  it in one trace.
- **Create the capture in the test method,** before the work starts. The call is synchronous, so the root it may
  start stays current for the test; a capture created inside an awaited `async` helper, a constructor or a hook
  does not hand its root to the test body.
- **Spans of other traces are not sampled** once the capture is scoped, so it does not make another test's spans
  recorded; a span that starts between `ForSource` and the call is, so chain the call. When it left spans out, a capture-level failure and a `HasChildSpan` or `HasChildSpanCount` failure say
  how many, after the tree (or after the line that says no spans were captured):
  `(3 span(s) of the listened sources were in other traces and left out, because this capture keeps only the trace it was scoped to)`.
  The count includes the spans of tests running in parallel on the source and of other work on it, such as a
  host's background spans, so it is a hint, not a proof: when the span you expected is missing, run the test alone,
  and a count above 0 then suggests that it went to another trace (a request through a client that does not send
  the trace, say).
- **Dispose the capture in the test method** (a `using` declaration): the root it may start stays current only
  in the flow that created it. Stop the spans the test starts before the capture is disposed: a span still running
  when the root stops makes the stopped root current again when it stops itself.
- **The left-out count** covers the spans the capture declined to sample once scoped and those it held from before
  the call; a span of another trace that started before the call and stopped after it is left out without being
  counted.
- **Do not use it to assert propagation:** a check that every span shares one trace cannot fail on a capture that
  keeps one trace. Assert `SharesTraceWith(...)` on an unscoped capture for that.

Without `InCurrentTrace()`, assertions scoped to the test's root (`ChildrenOf(root)`) are unaffected, and so are
lookups by a tag value that only this test uses (`FindByOperationNameAndTag("order.place", "order.id", orderId)`).
Assertions over the whole capture (`HasSpan`, `HasNoSpan`, `HasSpanCount`, `Captured`), `FindByOperationName` and
`SpanTreeRenderer.Render(capture)` can see another test's spans: scope the capture, or serialize the tests that emit
on the source with a keyed
constraint such as `[NotInParallel("Shop.Orders")]`, on every test that runs the code, not only on the tests that
capture.

*(v0.6.0+)* The analyzer [`TRACEA002`](#tracea002) points out a read of the whole capture on a capture that is not
scoped, in a test that may run in parallel, and its code fix adds `InCurrentTrace()` where the capture is created.

## Root spans and the test runner

Inside a TUnit test, `Activity.Current` is usually not `null`: TUnit's HTML report, on by default,
listens to every source and runs each test inside a test activity, and so does any other listener that
records TUnit's own activity sources, such as an OpenTelemetry tracer provider in the test host. The spans the code starts become children of that activity, so
`IsRoot()` fails for them although the code started no parent. Two consequences:

- **Assert the parent you control:** `IsChildOf(root)`, or `ChildrenOf(root)`, with the test's own
  root as in the worked example. For code that must start a new trace, set `Activity.Current = null`
  before the call; in an `async` test method the change does not leak out of the test. While it is
  `null`, a span the test starts outside any other span begins a new trace instead of joining the root
  it started earlier or the test's activity, so when more spans follow the call, save the previous value
  and restore it in a `finally` block. Such a span is in another trace, so a capture scoped with `InCurrentTrace()`
  leaves it out: assert it on an unscoped capture. The root that `InCurrentTrace()` starts when no activity is
  current is a parent as well, so `IsRoot()` fails for the code's spans under it too.
- **Sampling:** a lower result passed to `ForSource(name, ActivitySamplingResult)` takes effect only
  when no other listener records the span, because an activity's sampling is the maximum across all
  listeners. The HTML report listens to every source and records every span in a test's trace. With the
  report on, on a capture that is not scoped, a result above `PropagationData` (for example `AllData`)
  applies to spans outside the test's trace (`Activity.Current` cleared); `None` and `PropagationData`
  are raised to `PropagationData`, so the span is still created and captured. A capture scoped with
  `InCurrentTrace()` to the test's trace keeps only spans that the report records, so with the report on
  they are fully recorded whatever the result. With the report off and no other listener, the chosen
  result applies everywhere, except that a scoped capture returns `None` for a span of another trace, so
  `StartActivity` returns `null` for it. `ActivitySamplingResult.None` creates no activity, so
  nothing is captured unless another listener samples it.

## Finding a span

`FindByOperationNameAndTag` returns the span or `null`, so a test that uses the result first has to check it
for `null`. `HasSpanWithTag` is the assertion form: it fails with the captured spans when no span matches,
and awaiting it returns the span, so the test goes on with a span that is not `null`.

```csharp
using System.Diagnostics;

using var capture = SpanCapture.ForSource("Shop.Orders");

OrderService.Place(orderId: 42);

var place = await Assert.That(capture).HasSpanWithTag("order.place", "order.id", 42);
await Assert.That(place).HasStatus(ActivityStatusCode.Ok);
```

The tag value is compared by its invariant `ToString` form, as in `HasTagValue`: a `bool` tag matches `true`
and `"True"`, not `"true"`. When nothing matches, the failure shows each captured span with the tag, which
tells a wrong value from a missing span:

```text
Expected to include a span named 'order.place' with tag 'order.id' with the expected value
but none did (the value looked for was '43'); captured spans:
  order.place [Server, Ok] {order.id=42}
    order.persist [Client, Unset]
```

The name is `HasSpanWithTag` and not another `HasSpan` overload on purpose: a string third argument of
`HasSpan` would bind to the caller-expression parameter that TUnit adds.

A reason goes directly after `HasSpanWithTag` or `HasChildSpan`: the failure message carries it, and awaiting the
chain still gives the span.

```csharp
using System.Diagnostics;

using var capture = SpanCapture.ForSource("Shop.Orders");

OrderService.Place(orderId: 42);

var place = await Assert.That(capture).HasSpanWithTag("order.place", "order.id", 42).Because("placing an order is traced");
await Assert.That(place).HasStatus(ActivityStatusCode.Ok).Because("a placed order ends without error");
```

## Child spans

`HasChildSpan` and `HasChildSpanCount` take the parent span as the receiver and the capture as the first
argument. `HasChildSpan` returns the first matching child when awaited. Both find children with
`ChildrenOf`, so only direct children count.

```csharp
using System.Diagnostics;

var persist = await Assert.That(place).HasChildSpan(capture, "order.persist");
await Assert.That(persist).HasKind(ActivityKind.Client);

await Assert.That(place).HasChildSpanCount(capture, 1);
```

A failure lists the children the parent has and the captured spans as a tree.

## Rendering the spans as a tree

`SpanTreeRenderer.Render` prints the captured spans as an indented tree: the operation name, then the kind
and status, then the tags you select. The text holds no ids and no durations. Siblings, and the spans at the top
level, are ordered by start time, then by operation name (ordinal); spans equal in both keep the order in which
they were captured. The same spans captured in the same order therefore always give the same text, which suits
a snapshot test. The failures of the capture-level assertions and of `HasChildSpan` and `HasChildSpanCount`
print the captured spans as this tree (`HasSpanWithTag` adds the tag it looked for).

```csharp
var options = new SpanTreeOptions { TagKeys = ["order.id"] };
var tree = SpanTreeRenderer.Render(capture, options);

await Assert.That(tree).IsEqualTo(
    "order.place [Server, Ok] {order.id=42}\n" +
    "  order.persist [Client, Unset]");
```

A span whose parent was not captured (a remote parent, a span still running) appears at the top level. A
capture without spans renders as `<no spans>`. Line breaks inside a name or a value are written as `\n` and
`\r`, and a backslash as `\\`, so one span stays on one line and a real line break never looks like a backslash
followed by `n`. To keep the tree in a snapshot file, pass it to
`MatchesSnapshot()` from [`SnapshotAssertions.TUnit`](https://www.nuget.org/packages/SnapshotAssertions.TUnit/).

## Durations

```csharp
using System;

await Assert.That(place).HasDurationLessThan(TimeSpan.FromSeconds(2));
```

`HasDurationAtLeast(min)` is the other bound, for a span that must have waited, for example on a retry delay.

A span reads the real clock and has no `TimeProvider`, so a test cannot advance it: choose bounds with room
for a slow machine, and prefer an outcome assertion to a tight bound. A span that has not stopped has no
duration yet and fails both assertions. Negative bounds throw `ArgumentOutOfRangeException`.

## Entry points

Span assertions on `Assert.That(span)` where `span` is a `System.Diagnostics.Activity`:

| Assertion | Description |
|---|---|
| `HasOperationName(name)` | The span's `OperationName` equals `name` (ordinal). |
| `HasTag(key)` | The span carries a tag `key` with a non-null value. |
| `HasTagValue(key, value)` | The span's tag `key` matches `value` (compared by invariant `ToString`). |
| `HasStatus(status)` | The span's `Status` equals the given `ActivityStatusCode`. |
| `HasErrorStatus(description)` *(v0.5.0+)* | The span's `Status` is `Error` and its `StatusDescription` equals `description` (ordinal), as `SetStatus(ActivityStatusCode.Error, description)` sets them. .NET keeps a description only with `Error`. For an `Error` without a description, assert `HasStatus(ActivityStatusCode.Error)`. The failure names the status and description the span had, and the expected description. |
| `HasKind(kind)` *(v0.2.0+)* | The span's `Kind` equals the given `ActivityKind` (for example `Server` for an inbound request, `Client` for an outbound call). |
| `IsChildOf(parent)` | The span is a direct child of `parent` (same trace, `ParentSpanId` equals the parent's `SpanId`). With hierarchical activity IDs the `ParentId` is compared with the parent's `Id`; a hierarchical span is never the child of a W3C span. A span that has not started is nobody's child, also when `SetParentId` has filled in its parent ID. The failure names the span's actual parent. |
| `IsRoot()` *(v0.2.0+)* | The span has no parent: its `ParentId` is `null` (with W3C IDs that is the same as a default `ParentSpanId`). A span that has not started is a root unless `SetParentId` gave it a parent. Inside a TUnit test, the code's spans usually have the test runner's activity as parent: see [Root spans and the test runner](#root-spans-and-the-test-runner). |
| `HasEvent(name)` *(v0.2.0+)* | The span carries an `ActivityEvent` named `name` (lists the span's event names on failure). |
| `HasExceptionEvent()` *(v0.2.0+)* | The span carries the OpenTelemetry exception event (an `ActivityEvent` named `exception`). |
| `SharesTraceWith(other)` | The span shares `other`'s `TraceId` (with hierarchical IDs, its `RootId`). A span that has not started shares a trace with no span, not even with another unstarted span, also when `SetParentId` has filled in its trace ID. |
| `HasDurationLessThan(max)` / `HasDurationAtLeast(min)` | The stopped span's `Duration` is below `max` / at least `min` (real clock; see [Durations](#durations)). |
| `HasChildSpan(capture, name)` | `capture` holds a direct child of the span with that operation name; awaiting it returns the child. |
| `HasChildSpanCount(capture, count)` | `capture` holds exactly that many direct children of the span. |

Capture-level assertions on `Assert.That(capture)` where `capture` is a `SpanCapture`:

| Assertion | Description |
|---|---|
| `HasSpan(operationName)` | The capture contains a span with that operation name (shows the captured spans as a tree on failure). |
| `HasSpanWithTag(operationName, tagKey, tagValue)` | The capture contains a span with that operation name and tag value; awaiting it returns the span (see [Finding a span](#finding-a-span)). |
| `HasNoSpan(operationName)` *(v0.2.0+)* | The capture contains no span with that operation name. |
| `HasSpanCount(int)` *(v0.2.0+)* | The capture collected exactly that many spans. |

*(v0.5.0+)* `SpanCapture.ForSource(...).InCurrentTrace()` keeps only the spans of the test's trace, for every query and assertion; see [Parallel tests](#parallel-tests).

The `SpanCapture` core also exposes query helpers for locating spans without an assertion:
`FindByOperationName`, `FindByOperationNameAndTag`, and `ChildrenOf`, and `SpanTreeRenderer.Render` for the tree text. `ForSource` and `ForSources` have overloads (v0.2.0+) that take an `ActivitySamplingResult` to capture under a chosen sampling level (the second parameter of `ForSource`, the first of `ForSources`); see [Root spans and the test runner](#root-spans-and-the-test-runner) for when a lower level takes effect.

## Failure diagnostics

TUnit prints `Expected` and the assertion's expectation, then `but` and what the assertion found. The
expectation names the check; the text after `but` describes what was found, with names and values in
single quotes. A value the expectation cannot show (a tag value, the expected parent) appears once, in
parentheses:

```text
Expected to have status Error
but it was Ok
```

```text
Expected to be a child of the given parent span
but its parent was 'order.place' (span 1fc6d440a2bbf905) in trace 31bcce556ae3466de83bbe11ff2c5145 (expected 'order.cancel' (span 8b0ecb5f493f6354) in trace 31bcce556ae3466de83bbe11ff2c5145)
```

Capture-level failures show the captured spans as a tree (see
[Rendering the spans as a tree](#rendering-the-spans-as-a-tree)):

```text
Expected to include a span named 'order.refund'
but none did; captured spans:
  order.place [Server, Ok]
    order.persist [Client, Unset]
```

TUnit builds the failure text, so its exact format can differ between TUnit versions.

Every span assertion also accepts `.Because(reason)` to attach a domain explanation to the failure,
the same as any other TUnit assertion (it is inherited from the base assertion type):

```csharp
await Assert.That(span).HasTagValue("process.id", workerId).Because("the worker stamps its pid");
```

## Analyzers

*(v0.6.0+)* The TracingAssertions.TUnit package ships two analyzers for test code, each with a code fix. Both rules
are information: the IDE shows them as suggestions with a light bulb for the fix, they do not appear in build output,
and they do not fail a build that treats warnings as errors. Raise a rule in `.editorconfig` to enforce it (see
[Configuring the rules](#configuring-the-rules)). Each diagnostic links to its section below.

| Rule | Severity | Reports | Code fix |
|---|---|---|---|
| [`TRACEA001`](#tracea001) | Info | `HasStatus(ActivityStatusCode.Error)` and an `IsEqualTo` on the `StatusDescription` of the same span, in two adjacent statements | One `HasErrorStatus(description)` |
| [`TRACEA002`](#tracea002) | Info | A read of the whole capture (`HasSpan`, `HasNoSpan`, `HasSpanCount`, `Captured`, `FindByOperationName`, `SpanTreeRenderer.Render`) on a capture that is not scoped to the test's trace, in a test that may run in parallel | `.InCurrentTrace()` where the capture is created |

The package is for test projects only, so the rules read every file of a project that references it; generated code
is left out. They ship in the adapter, not in the core: they guard its assertions, so a project that references only
`TracingAssertions` gets none.

### TRACEA001

**Error status checked in two steps** (Info). Reports two statements next to each other that assert the error status
of one span and its description, in either order:

```csharp
using System.Diagnostics;

// Reported.
await Assert.That(span).HasStatus(ActivityStatusCode.Error);
await Assert.That(span.StatusDescription).IsEqualTo("Payment declined");
```

The fix makes them one statement:

```csharp
await Assert.That(span).HasErrorStatus("Payment declined");
```

`HasErrorStatus` *(v0.5.0+)* checks the status `Error` and the description in one assertion, ordinally, as TUnit's
`IsEqualTo` compares strings, so for a description that is not `null` the test checks the same thing, and the rule
reports only such descriptions; its failure names the status and the description the span had.

What counts as the two steps:

- **Next to each other** in a block or a `case` section, with nothing but white space and line breaks inside them and
  between them. A comment or a directive inside either statement or between them leaves them alone, so the fix loses
  nothing; the comments before the first statement and after the last are kept.
- **The same span**, written the same way in both: a local, a parameter, `this`, or a field or property (not an
  indexer) of one of those or of a type. The parentheses and the `!` around it do not count, and
  `span!.StatusDescription` and `span?.StatusDescription` are the description of `span`;
  `span?.Parent!.StatusDescription` is the parent's. `_span` and `this._span` are different text and do not pair.
  A property used as the span, such as `Activity.Current`, is taken to return the same span when read twice: the two
  statements read it twice, the fix reads it once. A cast in it counts when it calls nothing (`((Holder)held).Span`); a
  user-defined conversion is a call.
- **The description** is the one positional argument of TUnit's `IsEqualTo`, a string known not to be `null`:
  `HasErrorStatus` throws `ArgumentNullException` on `null`, where `IsEqualTo(null)` passes on a span without a
  description. Known means a constant that is not `null`, or a value the nullable analysis sees as not `null` without a
  `!` on it, which only silences the compiler (with nullable reference types off it sees nothing, so a local or a
  parameter of another method does not count). The rule takes that analysis as given: it does not see a `null!` stored
  in a local or a field that is declared not to hold `null`. A
  parameter of a test counts only when every data source of the test is an `[Arguments]` with a string at the
  parameter's position and the test, which has a block body, never assigns the parameter (also not in a lambda or
  through `ref` or `out`), also with nullable reference types off: the parameter's type says nothing of what
  `[Arguments(null)]` or a `[MethodDataSource]` passes.
- **A description that is read, not computed**: a constant, a local, a parameter, or an instance field (of `this`, or
  of a local, a parameter or another instance field), with no property anywhere in it, not even one of the span, no
  static field that is not a constant, and no cast. `HasErrorStatus` evaluates it before it checks the status and reads
  the description, where the two statements evaluate it after the first check, so code that runs there and changes the
  span could pass in two statements and fail in one: a call or a property getter that resets its status, or a static
  constructor that does, which the first read of a static field can run.
- **One argument** to each call: a second argument of `Assert.That` or `HasStatus`, the text the failure message shows
  for the value (`Assert.That(span, "the order span")`), leaves the two statements alone.
- **Nothing chained** after either assertion.

Left alone: another status, a status held in a variable, two different spans, a statement, a comment or a directive
between the two or inside either of them, a chain (`.And.HasTag(...)`, `.IgnoringCase()`, `.Because(...)`), an
`Assert.That` or `HasStatus` with a second argument, an `IsEqualTo` with a comparison, a comparer or a named argument,
a description that may be `null` (a `null` constant, a value with nullable reference types off, a `string?` value, a
parameter of a test that another data source than `[Arguments]` feeds, that an `[Arguments]` gives `null` or no
string, or that the test assigns or has no block body to look into), a description that is computed (a call, an
`await`, an interpolated string, a concatenation or a cast that is not a constant), or reads a property (a static
property, `span.DisplayName`, a field of a property) or a static field (a `static readonly` field, `string.Empty`; a
`const` is reported), and a span that a second read could change, such as `capture.FindByOperationName("order.place")`
or `spans[0]`: read it into a local first. Also left alone: a pair whose merged statement would call another
`HasErrorStatus`, such as one the project declares in an enclosing namespace, which C# picks before the one of this
package. A `HasStatus` or `IsEqualTo` that is not TracingAssertions' or TUnit's, and an `Assert.That` that is not
TUnit's, are not looked at.

The fix keeps the `Assert.That(...)` of the `HasStatus` statement and its type arguments, takes the argument of the
`IsEqualTo`, and puts the statement where the first of the two was, with the comments before the first and after the
last.

### TRACEA002

**Whole capture read in a test that may run in parallel** (Info). A capture listens process-wide: until it is scoped,
it collects the spans of every trace on its sources, those that tests running at the same time emit included, so a
read of the whole capture can pass, fail or return a span because of another test. Reports the capture at each read of
the whole capture:

- `Assert.That(capture)` followed by `HasSpan`, `HasNoSpan` or `HasSpanCount` (also after `.And` or `.Or`, once per
  `Assert.That`);
- `capture.Captured`, `capture.FindByOperationName(...)` and `SpanTreeRenderer.Render(capture)`, which read every span
  of the capture the same way: `FindByOperationName` returns the first span of that name, which can be another
  test's, and `Render` prints them all;

when

- the capture is a `using` local of the same method, declared as a `SpanCapture` (or with `var`) and created with
  `SpanCapture.ForSource(name)` or `SpanCapture.ForSources(names)`, and the method neither calls `InCurrentTrace()` on it nor hands it on (see Left
  alone below);
- the method is a TUnit test (`[Test]`) that TUnit may run at the same time as other tests: no `[NotInParallel]` on the
  method, on the method it overrides, on its class or a base class of it, or on the assembly, and no `[ParallelGroup]`
  that it has to itself (see below), and that TUnit runs with others: no `[Skip]` or `[Explicit]` on it, the method it
  overrides, its class, a base class or the assembly (a class derived from `[Skip]` can decide at run time not to
  skip, so it does not count; TUnit 1.92.1 runs an `[Explicit]` test only when the filter matches explicit tests and no
  others, so never together with ordinary tests. Explicit tests that one filter matches can overlap each other; the
  rule leaves that out, as such a run is started by hand). A test of an abstract class
  runs only in the classes that inherit it with `[InheritsTests]` and do not override it, under their attributes, so
  it is reported unless every such class of the project keeps it apart that way. TUnit 1.92.1 does not run the test in
  a class that overrides it: an override with `[Test]` is a test of that class, and one without it runs as no test at
  all. So when every inheriting class overrides the test, it never runs. It is also reported when the project has no
  inheriting class, because the analyzer cannot see how the test runs.

```csharp
// Reported at both assertions.
using var capture = SpanCapture.ForSource("Shop.Orders");

OrderService.Place(42);

await Assert.That(capture).HasSpanCount(1);
await Assert.That(capture).HasNoSpan("order.refund");
```

The fix scopes the capture where it is created, so every read of it is scoped at once:

```csharp
using var capture = SpanCapture.ForSource("Shop.Orders").InCurrentTrace();
```

`InCurrentTrace()` keeps only the spans of the current trace: the trace of the activity that is current when it is
called (inside a TUnit test, the test's own while TUnit's HTML report is on, the default), or, when none is, of a root
activity that the capture starts and stops when it is disposed. The spans of other traces, such as those of a test
running in parallel on the same source, are left out, and the capture stops sampling them. What is in the trace and
what is not is under [Parallel tests](#parallel-tests). The fix does not go on the assertion
(`Assert.That(capture.InCurrentTrace())`): a second call on the same capture throws, and a call after the work, when
no activity is current, starts a new trace that holds none of the spans the work emitted.

What TUnit 1.92.1 runs in parallel, as the rule reads it:

- **`[NotInParallel]`** counts on the test method, the methods it overrides, its class and the base classes, and the
  assembly, as TUnit reads it from there. A `[NotInParallel]` on a class around the test's class does not count:
  TUnit does not read it, and such a test runs at the same time as the others.
- **A keyed `[NotInParallel("Shop.Orders")]`** counts too, but it does not take the test out of the parallel run: it
  keeps the test from overlapping with the tests that carry the same key. The rule trusts the advice under
  [Parallel tests](#parallel-tests): put the key on every test that emits on the source, and those tests do not overlap.
  A test without the key that runs the same code can still put spans into the capture.
- **`[ParallelGroup("orders")]`** counts when the test has its group to itself. TUnit runs each group after the tests
  without a constraint and the keyed ones, one group after another, so a test in a group overlaps only the other tests
  of its group. A test's group is its nearest `[ParallelGroup]`: the one on the method (or a method it overrides), else
  on its class, else on a base class, else on the assembly. The group is the test's own when no other test of the
  project has the same nearest group, leaving out tests with `[NotInParallel]` (TUnit runs the tests of a group that
  also have `[NotInParallel]` after every plain group), skipped and `[Explicit]` tests, which do not run with it, and a
  base test that the class running it overrides, with `[Test]` or without (TUnit runs neither in that class; an
  override with `[Test]` counts as a test of the class), and the test runs once. It runs more than once with the nearest
  `[Repeat(n)]` above 0 (n + 1 runs), with more than one data source on the method or on its class (two `[Arguments]`
  rows, say), with a `[MatrixDataSource]` or `[PairwiseDataSource]` of more than one row on the method or on its class,
  and as the test of an abstract class that two classes inherit. The rows are the combinations of the values that the
  parameters' `[Matrix(...)]` list (a value listed twice counts twice, unless `Excluding` is given) or, for a `bool` or
  enum parameter without listed values, of every value of its type, less those equal to a `[MatrixExclusion]`. A single
  `[MethodDataSource]`, and the values of `[MatrixRange]`, `[MatrixMethod]` or another class derived from `[Matrix]`,
  count as one run: the analyzer cannot count those rows. An attribute derived from `[ParallelGroup]` can give its base
  class any key, so the rule does not know its group: a test with one does not count as alone, and neither does any
  other test of the project while there is one.
- **`[ParallelLimiter<...>]`** does not count: it caps how many tests run at once, and the test still runs at the same
  time as tests without a constraint.
- **A test that a class inherits with `[InheritsTests]`** runs under the attributes of that class, also when it comes
  from a generic abstract class.

The rule is information, not a warning, because the analyzer cannot see whether other tests emit on the same sources
(a test whose source is its own, such as a source name no other test uses, is not affected), or whether a test works
outside its own trace on purpose. For such a test the fix is wrong: the scoped capture leaves the spans of the other
trace out, so `HasSpan` and `HasSpanCount(n)` fail, and `HasNoSpan` and `HasSpanCount(0)` pass because they then
cover only the test's trace. Keep the capture unscoped and suppress the rule (or serialize the tests with
`[NotInParallel]`) when the spans come from:

- **an explicit parent context or a new root:** `source.StartActivity("op", kind, parentContext)` with a context of
  another trace, such as a new root context
  `new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(), ActivityTraceFlags.None)`, or a
  span started after `Activity.Current = null`;
- **a message consumer** that starts a new root for each message, or continues the trace the message carries;
- **Microsoft's `WebApplicationFactory` client**, which does not send the trace (TUnit's `TestWebApplicationFactory`
  does);
- **work queued without the execution context:** `ThreadPool.UnsafeQueueUserWorkItem`, or a thread started under
  `ExecutionContext.SuppressFlow()`;
- **a check that spans share a trace** (`SharesTraceWith`), which cannot fail on a capture that keeps one trace.

The scoped creation also throws when the current activity uses hierarchical ids, which carry no trace id: on a capture
not yet scoped, `InCurrentTrace()` disposes the capture and throws `InvalidOperationException` when `Activity.Current`
is not a W3C activity, for example under a parent started with `SetIdFormat(ActivityIdFormat.Hierarchical)`, or with
`Activity.DefaultIdFormat = ActivityIdFormat.Hierarchical` and `Activity.ForceDefaultIdFormat = true`. With no current
activity it starts a W3C root and does not throw.

Left alone: a capture scoped where it is created or later in the method (`capture.InCurrentTrace();` or
`capture?.InCurrentTrace();`); a capture created with a sampling overload, `ForSource(name, sampling)` or
`ForSources(sampling, names)`, since a test that picks the sampling result usually starts its spans outside the
test's trace, where the chosen result takes effect (see Sampling under
[Root spans and the test runner](#root-spans-and-the-test-runner)); a capture whose
creation the analyzer does not see (a field, a parameter, the result of a helper, a local without `using`) or that is
held as another type (`using IDisposable capture = ...`); a capture
the method hands on, because a helper could scope it: passed to a method that is not TUnit's or TracingAssertions',
copied to another variable, or used in any other way than a member access or such a call; reads of a part of the
capture: `HasSpanWithTag` and `FindByOperationNameAndTag` (lookups that other tests do not affect when the tag value
is the test's own), `ChildrenOf(root)`, `HasChildSpan` and `HasChildSpanCount`; a name taken with `nameof`; a method
that is not a test; a test that TUnit skips, never runs with ordinary tests (`[Explicit]`) or never runs (every class that inherits it
overrides it); and a test that
`[NotInParallel]` or a `[ParallelGroup]` of its own keeps apart as described above.

### Configuring the rules

The severities go in an `.editorconfig`, as for any analyzer. A section path with a folder in it is relative to the
folder of the `.editorconfig` file, so this one belongs in the `.editorconfig` at the repository root:

```ini
# The root .editorconfig. Every test project: the error status in one step, captures scoped.
[tests/**.cs]
dotnet_diagnostic.TRACEA001.severity = warning
dotnet_diagnostic.TRACEA002.severity = warning
```

In an `.editorconfig` in a test project's own folder, `[*.cs]` covers that project; `none` turns a rule off. A
`dotnet_analyzer_diagnostic.severity = warning` line makes every analyzer rule that is enabled by default and has no
more specific severity entry a warning, these two included, so `TreatWarningsAsErrors` then fails on them unless
`dotnet_diagnostic.TRACEA001.severity = suggestion` (and the same for `TRACEA002`) sets them back: an entry for one
rule (`dotnet_diagnostic.<ID>.severity`) or for its category (`dotnet_analyzer_diagnostic.category-<Category>.severity`)
takes precedence over the blanket one. A rule that is off by default stays off under the blanket line until a
`dotnet_diagnostic.<ID>.severity` entry turns it on. `AnalysisMode=All` alone does not raise these two: it sets the
severities of the .NET analyzers' own rules. A single intended case takes a `#pragma warning disable TRACEA002` around
it, with a comment that says why.

## Compared with other ways to test spans

Checked on 2026-11-13.

- **The OpenTelemetry in-memory exporter** (`OpenTelemetry.Exporter.InMemory`, added with
  `AddInMemoryExporter` on a `TracerProviderBuilder`) collects what the SDK pipeline exports into a list.
  Use it when the test must prove the SDK setup itself: samplers, processors, resource attributes.
  `SpanCapture` has no SDK and no dependency; it listens to the `ActivitySource` directly, so it sees the
  spans as the code emitted them, and it comes with the queries and the assertions above.
- **A hand-written `ActivityListener`** is what `SpanCapture` is, packaged: the listener's lifetime follows
  a `using`, several sources can be captured at once, and the assertions fail with the captured spans.
- **TUnit.OpenTelemetry** wires an OpenTelemetry provider into the test process, exports TUnit's own test
  spans and correlates the spans of the code under test with the test that ran it. It has no API for
  asserting on spans. It complements this package: it shows the spans of a test run, this one asserts on
  them inside a test. TUnit's HTML report and TUnit.OpenTelemetry are also why a test's spans have the
  test runner's activity as parent (see [Root spans and the test runner](#root-spans-and-the-test-runner)).

## Design notes

### Why a raw `ActivityListener`, not the OpenTelemetry SDK

Capture is a BCL `ActivityListener` over an `ActivitySource`, not an OpenTelemetry `TracerProvider` with an in-memory exporter. That keeps the core `TracingAssertions` package free of NuGet dependencies (`System.Diagnostics.DiagnosticSource` is in the shared framework; the adapter depends only on TUnit and the core) and AOT-safe, and it matches how production code emits spans (a plain `ActivitySource`) without standing up an SDK pipeline in the test.

### Why per-test capture, disposed via `using`

`SpanCapture` is a `using`-scoped handle that attaches its listener on creation and detaches on `Dispose`, with a fresh collection per instance. A test sees only the spans that stopped while its capture was active, with no process-wide singleton carrying spans over from earlier tests, and the listener lives exactly as long as the test that needs it. Tests that run at the same time on the same source still see each other's spans, unless the capture is scoped with `InCurrentTrace()`; see [Parallel tests](#parallel-tests).

## Stability intent (pre-1.0)

This is a 0.x release and the public API may evolve.

- **Additive changes** (new entry points, new chain methods) ship in any patch without breaking
  ApiCompat.
- **Breaking changes** to existing signatures bump the minor version (0.X.0) and are called out in the
  [CHANGELOG](CHANGELOG.md).
- From 0.1.0, `PackageValidationBaselineVersion` pins to the previous shipped version so ApiCompat
  catches binary breaks at pack time; `CompatibilitySuppressions.xml` records accepted differences.

The 1.0 milestone signals API stability.

## Roadmap

Shipped in **0.1.0**: multi-source capture, the span-query helpers (`FindByOperationName`,
`FindByOperationNameAndTag`, `ChildrenOf`), and the tag / status / parent-child / same-trace
assertions plus capture-level `HasSpan`. Shipped in **0.2.0**: `HasKind`, `IsRoot`, `HasEvent`,
`HasExceptionEvent`, `HasNoSpan`, `HasSpanCount`, and capture under a chosen sampling result.
Shipped since: the span lookup that hands back the span (`HasSpanWithTag`), the child-span and duration
assertions, the tree renderer with the tree in every capture-level failure, failure texts that state
the expectation once, and relationships that work with hierarchical activity IDs. Shipped in **0.5.0**: a
capture scoped to the test's trace (`InCurrentTrace`) and `HasErrorStatus(description)`. Shipped in **0.6.0**:
the first [analyzers](#analyzers), `TRACEA001` and `TRACEA002`, each with a code fix.

Deferred (no current demand): span links and baggage, multi-level child-chain matchers, and type-aware
(non-`ToString`) tag matching.

Demand-driven; no fixed timeline.

## Family compatibility

The nine assertion-family packages: `LogAssertions.TUnit`, `TimeAssertions.TUnit`,
`SnapshotAssertions.TUnit`, `MathAssertions.TUnit`, `JsonAssertions.TUnit`, `SseAssertions.TUnit`,
`GrpcAssertions.TUnit`, `TracingAssertions.TUnit`, and `MetricsAssertions.TUnit`: release independently and target every .NET
version in Microsoft support, currently .NET 10 and .NET 11 (see the
[TFM policy in CONVENTIONS.md](CONVENTIONS.md#tfm-policy) for the rotation schedule). **Mix versions
freely.** Each package ships under SemVer with `EnablePackageValidation` strict-mode ApiCompat against
its previous baseline, so binary breaks within a version line are caught at pack time.

## Pair with

- **[`LogAssertions.TUnit`](https://www.nuget.org/packages/LogAssertions.TUnit/)**: fluent log assertions over `Microsoft.Extensions.Logging.Testing.FakeLogCollector`.
- **[`TimeAssertions.TUnit`](https://www.nuget.org/packages/TimeAssertions.TUnit/)**: `TimeProvider`-aware time assertions and cross-cutting `.WithinTimeBudget(...)` chain methods. Span duration assertions read the real clock (a span has no `TimeProvider`), so they suit coarse budgets; use it for timers, delays and anything a fake clock can drive.
- **[`SnapshotAssertions.TUnit`](https://www.nuget.org/packages/SnapshotAssertions.TUnit/)**: text-snapshot assertions for API-surface tests and similar deterministic-string scenarios.
- **[`MathAssertions.TUnit`](https://www.nuget.org/packages/MathAssertions.TUnit/)**: tolerance-aware fluent assertions over numeric and geometric types.
- **[`JsonAssertions.TUnit`](https://www.nuget.org/packages/JsonAssertions.TUnit/)**: fluent JSON assertions over `System.Text.Json` and HTTP response bodies.
- **[`SseAssertions.TUnit`](https://www.nuget.org/packages/SseAssertions.TUnit/)**: fluent Server-Sent Events wire-format assertions.
- **[`GrpcAssertions.TUnit`](https://www.nuget.org/packages/GrpcAssertions.TUnit/)**: fluent gRPC outcome assertions plus the `GrpcCallBuilder` test-double helper.
- **[`MetricsAssertions.TUnit`](https://www.nuget.org/packages/MetricsAssertions.TUnit/)**: fluent assertions over `System.Diagnostics.Metrics` instruments (counters, histograms, gauges), built on `MetricCollector`.

## Contributing

Issues and pull requests welcome. Before opening a PR:

- Run `dotnet build` and `dotnet test` locally; the CI pipeline enforces the same quality bar (zero warnings as errors, 90% line / 90% branch coverage minimum).
- Match the existing code style (`.editorconfig` is authoritative; `dotnet format` covers formatting).
- For new assertions, include a test for both the happy path and a representative failure case.

For larger ideas, open a [Discussion](https://github.com/JohnVerheij/TracingAssertions.TUnit/discussions) first to align on direction before investing implementation time.

See [CONTRIBUTING.md](CONTRIBUTING.md) for the full PR review checklist, and [CONVENTIONS.md](CONVENTIONS.md) for the family-wide code conventions shared across the assertion family.

## License

[MIT](LICENSE). Copyright (c) 2026 John Verheij.
