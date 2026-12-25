# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> *History note:* All version sections were reformatted on 2026-07-05 for one-time
> [CONVENTIONS &sect;CHANGELOG](CONVENTIONS.md) conformance: forbidden sub-headers folded into
> the six Keep a Changelog headers, non-user-facing content removed (internal refactors, test
> counts, coverage numbers, CI and build hygiene, governance churn, roadmap notes), bullets
> kept in past-tense active voice with code-formatted API leads. The nuget.org Release Notes
> tab and the GitHub Release for each shipped version are unchanged. A CI `family-lint` gate
> keeps future sections conforming; each is frozen per Rule 7 once shipped.

## [Unreleased]

## [0.6.1] - 2026-12-25: failures keep the exception that caused them

### Changed

- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.92.1 to 1.95.10.

### Fixed

- **Every assertion** lost the exception of a source that threw, such as a delegate that looks up the span. The failure named only its type. It is now the inner exception of the failure, so the test output shows its message and stack trace.

## [0.6.0] - 2026-12-16: the first analyzers, with code fixes

### Added

- **Analyzers for test code**, shipped in the TracingAssertions.TUnit package (a project that references only the `TracingAssertions` core gets none), each with a code fix. Both rules are information: suggestions in the IDE, not in build output. A `dotnet_analyzer_diagnostic.severity = warning` line makes every analyzer rule that is enabled by default and has no more specific severity entry a warning, these two included, so a project with that line and `TreatWarningsAsErrors` fails on them until they are fixed or set back in `.editorconfig` (`dotnet_diagnostic.TRACEA001.severity = suggestion`, the same for `TRACEA002`). Each diagnostic links to its README section.
- **`TRACEA001`** (info): `await Assert.That(S).HasStatus(ActivityStatusCode.Error);` and `await Assert.That(S.StatusDescription).IsEqualTo(d);` (also `S!.` and `S?.`, not `S?.Parent!.`) next to each other, in either order, with nothing but white space and line breaks inside them and between them (no comment or directive, which the fix would lose), on the same span `S`: a local, a parameter, `this`, or a field or property (not an indexer) of one of those or of a type, written the same way in both (a property used as the span, such as `Activity.Current`, is taken to return the same span when read twice: the fix reads it once; a user-defined conversion in it is a call and leaves the pair alone). `d` is the one positional argument, a string known not to be `null` (`HasErrorStatus` throws on `null` where `IsEqualTo(null)` passes on a span without a description): a constant that is not `null`, or a value the nullable analysis sees as not `null` without a `!` on it (with nullable reference types off, a local or a parameter of another method does not count) that is a local, a parameter, or an instance field (of `this`, or of a local, a parameter or another instance field), with no property anywhere in it, not even one of `S`, no static field that is not a constant, and no cast (`HasErrorStatus` evaluates it before it checks the status, so a call, a property getter, a conversion operator or a static constructor that changes the span could change the result). A parameter of a test counts only when every data source of the test is an `[Arguments]` with a string at its position and the test, which has a block body, never assigns it (also not in a lambda or through `ref` or `out`). `Assert.That` and `HasStatus` have one argument (a second one, the text the failure message shows for the value, leaves the statements alone), and nothing is chained after either assertion. A pair whose merged statement would call another `HasErrorStatus`, such as one the project declares in an enclosing namespace, is left alone. The code fix makes them one `await Assert.That(S).HasErrorStatus(d);`, in the place of the first statement, with the first statement's leading trivia and the last one's trailing trivia.
- **`TRACEA002`** (info): a read of the whole capture, that is `HasSpan`, `HasNoSpan` or `HasSpanCount` on `Assert.That(capture)` (also after `.And` or `.Or`, once per `Assert.That`), `capture.Captured`, `capture.FindByOperationName(...)` or `SpanTreeRenderer.Render(capture)`, where `capture` is a `using` local of the same method, declared as a `SpanCapture` or with `var`, created with `SpanCapture.ForSource(name)` or `SpanCapture.ForSources(names)` (not with a sampling overload, which marks a test that works outside its trace) and the method neither scopes it with `InCurrentTrace()` nor hands it on, in a TUnit test that may run in parallel with the others: no `[NotInParallel]` (bare or with keys) on the method, a method it overrides, its class, a base class, or the assembly, no `[ParallelGroup]` that it has to itself, no `[Skip]` (not a class derived from it, which can decide at run time) or `[Explicit]` (which TUnit 1.92.1 runs only when the filter matches explicit tests and no others) on the method, a method it overrides, its class, a base class or the assembly, and for a test of an abstract class (also a generic one), not every class that inherits it with `[InheritsTests]` and does not override it keeps it apart that way, as TUnit runs it under the attributes of that class (when every such class overrides it, TUnit never runs it). A keyed `[NotInParallel]` counts because tests that share the key, as the README advises for every test that emits on the source, do not overlap. A `[ParallelGroup]` counts when the test has its group to itself: TUnit 1.92.1 runs each group after the tests without a constraint and the keyed ones, one group after another, so a test overlaps only the other tests of its group. A test's group is its nearest `[ParallelGroup]` (the method's, else the class's, else a base class's, else the assembly's); the group is the test's own when no other test of the project has it as its nearest group, leaving out tests with `[NotInParallel]` (TUnit runs the tests of a group that also have `[NotInParallel]` after every plain group), skipped and `[Explicit]` tests, and base tests that the running class overrides, with `[Test]` or without (TUnit 1.92.1 runs neither there), and the test runs once, that is without the nearest `[Repeat(n)]` above 0, more than one data source on the method or its class, a `[MatrixDataSource]` or `[PairwiseDataSource]` of more than one row on the method or its class (the combinations of the values the `[Matrix(...)]` parameters list less their `Excluding` values, or of every value of a `bool` or enum parameter without them, less those equal to a `[MatrixExclusion]`), or two classes that inherit it (a single `[MethodDataSource]` counts as one run). An attribute derived from `[ParallelGroup]` can give any key, so its group is not known, and no test of the project counts as alone while there is one. `[ParallelLimiter<...>]` and a `[NotInParallel]` on a class around the test's class do not count: TUnit 1.92.1 runs such tests at the same time as tests without a constraint. The capture then also holds the spans that tests running at the same time emit on its sources. The code fix appends `.InCurrentTrace()` to the `ForSource` or `ForSources` call that creates the capture, so every read of it keeps only the test's trace; the README lists the tests for which that is wrong.

### Changed

- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.90.2 to 1.92.1.
- **README: Analyzers** describes each rule, what it leaves alone, its code fix, the tests for which the `TRACEA002` fix is wrong, and how to change a rule's severity in `.editorconfig`; **Parallel tests** points to `TRACEA002` and names `SpanTreeRenderer.Render(capture)` among the reads of the whole capture that another test's spans affect.

## [0.5.0] - 2026-12-02: a capture scoped to the test's trace, HasErrorStatus

### Added

- **`SpanCapture.InCurrentTrace()`** keeps only the spans of the current trace: the trace of `Activity.Current` when it is called (inside a TUnit test, the test's own trace while TUnit's HTML report is on), or of a root activity that the capture starts when there is none and stops when it is disposed. Spans of other traces, such as those of a test running in parallel on the same source, are left out of `Captured`, the queries and every assertion, also those that stopped before the call, and the capture no longer samples them. Whole-capture assertions (`HasSpan`, `HasNoSpan`, `HasSpanCount`) become safe in parallel without `[NotInParallel]` when each test has its own trace; a negative or zero-count assertion covers that trace only, so a span the code starts outside it passes `HasNoSpan`. Call it right after `ForSource` or `ForSources`, in the test method, before the work starts. It throws `InvalidOperationException` when the capture is already scoped, by an earlier call or by one at the same time (the capture stays in use), or, on a capture not yet scoped, when the current activity uses hierarchical ids, which carry no trace id, and `ObjectDisposedException` on a disposed capture. The call on hierarchical ids disposes the capture first, as does a call whose root a listener fails to start (it stops the root and lets the listener's exception through), so a chained call leaks no listener.
- **`HasErrorStatus(description)`** on a span asserts the status `Error` with that `StatusDescription` (ordinal), as `SetStatus(ActivityStatusCode.Error, description)` sets them. The failure names the status and the description the span had, and the expected description, both quoted with line breaks written out. It is not an overload of `HasStatus`, because a string second argument would bind to the caller-expression parameter of `HasStatus(status)`.

### Changed

- **A capture-level failure, and a `HasChildSpan` or `HasChildSpanCount` failure, on a capture scoped with `InCurrentTrace()`** says, after the tree or the line that no spans were captured, how many spans of other traces it left out, also those that no listener created (not one that started before the call and stopped after it). The count includes the spans of tests running in parallel on the source and of other work on it, such as a host's background spans, so it is a hint, not a proof: run alone, a count above 0 suggests that the expected span went to another trace (a request through a client that does not send the trace, say).
- **README: Parallel tests** now leads with `InCurrentTrace()`: what is in the test's trace and what is not.

## [0.4.0] - 2026-11-17: a reason after HasSpanWithTag and HasChildSpan keeps the span

### Changed

- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.85.0 to 1.86.0, the first TUnit whose `Because` returns the assertion it is called on for the assertions TUnit generates ([TUnit #7787](https://github.com/thomhurst/TUnit/issues/7787)). TUnit 1.86.0 also makes a collection check that chains to the next one without `.And` or `.Or` a compile error ([TUnit #7791](https://github.com/thomhurst/TUnit/pull/7791)); such a chain checked only its last check before.

### Fixed

- **`HasSpanWithTag(...).Because(reason)` and `HasChildSpan(...).Because(reason)`** give the span when awaited. Before, awaiting the chain gave the assertion's subject (the capture, or the parent span), so `Activity span = await Assert.That(capture).HasSpanWithTag(...).Because("...")` did not compile, and a caller dropped the reason or looked the span up twice.

## [0.3.0] - 2026-11-15: span tag, child span and duration assertions, span tree renderer, .NET 11

### Added

- **`Assert.That(capture).HasSpanWithTag(operationName, tagKey, tagValue)`** asserts that the capture holds a span with that operation name and tag value, and awaiting it returns the span, so a test goes on with a span that is not `null` instead of looking it up and checking for `null`. The tag value is compared by its invariant `ToString` form, as in `HasTagValue`. When no span matches, the failure shows every captured span with the tag.
- **`Assert.That(parent).HasChildSpan(capture, operationName)`** (awaiting it returns the first matching child) and **`HasChildSpanCount(capture, count)`** assert on the direct children of a span.
- **`Assert.That(span).HasDurationLessThan(max)`** and **`HasDurationAtLeast(min)`** assert on `Activity.Duration`. A span reads the real clock, so bounds need room for a slow machine. A span that has not stopped fails both.
- **`SpanTreeRenderer.Render(capture, options)`** prints the captured spans as an indented tree: operation name, kind, status and the tags chosen with `SpanTreeOptions.TagKeys`, without ids or durations. Siblings are ordered by start time, then operation name, and spans equal in both keep their capture order, so the same capture gives the same text and it suits a snapshot test. Line breaks in names and values are written as `\n` and `\r` and a backslash as `\\`, so one span is one line and a real line break never reads like a backslash followed by `n`.
- **.NET 11:** both packages target `net10.0` and `net11.0`.

### Changed

- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.80.0 to 1.85.0: 1.83.0 is the first TUnit with a `net11.0` asset, and 1.85.0 keeps TUnit's OpenTelemetry and ASP.NET Core packages on OpenTelemetry 1.20.x for `net10.0`, so a project with one version for all its TUnit packages gets no .NET 11 packages there.
- **Failure texts of every span and capture assertion** now follow one rule: TUnit prints the expectation once (`Expected to have status Error`), and the text after `but` describes what was found (`but it was Ok`), with names and values in single quotes; a value the expectation cannot show appears once, in parentheses. Before, each text started with the expectation again, so TUnit printed it twice. A test that matches on the old wording needs updating.
- **`HasSpan`, `HasNoSpan` and `HasSpanCount`** show the captured spans as a tree when they fail, where `HasSpan` listed operation names and the other two did not list spans.
- **`IsChildOf`** names the span's actual parent (by operation name when known) and the expected one when it fails, not only span ids.

### Fixed

- **`IsChildOf`, `IsRoot`, `SharesTraceWith` and `SpanCapture.ChildrenOf` with `ActivityIdFormat.Hierarchical` ids.** They compared W3C ids only, which are all default with hierarchical ids, so unrelated spans passed and every span was a root. They now compare `ParentId`, `Id` and `RootId` for hierarchical spans. A hierarchical span is never related to a W3C span.
- **`IsChildOf` and `SharesTraceWith` with spans that have not started.** An unstarted span has no id of its own yet. Its other ids are default, so two such spans passed both assertions because default equals default, or `Activity.SetParentId` has already filled in its parent, root and trace ids, so a child configured with its parent passed `IsChildOf` and two spans configured with one trace passed `SharesTraceWith`. A span that has not started is now nobody's child and shares a trace with no span. `IsRoot` still passes for an unstarted span without a parent id.
- **`IsRoot` with a W3C span whose parent id is not a W3C id** (for example a hierarchical id given to `Activity.SetParentId(string)`). Its parent span id stays default, so it passed as a root although it has a parent. It now fails, and the failure shows the parent id.
- **Line breaks in activity ids in the failure of `IsChildOf`, `IsRoot` and `SharesTraceWith`.** A parent id, a hierarchical id or a root id is a string the caller supplies (for example through `Activity.SetParentId(string)`) and can hold a line break, which started a new line in the failure. Line breaks in an id are now written as `\n` and `\r`, and a backslash as `\\`, as in names and tag values.
- **`HasSpanWithTag` failure when the capture grows during the lookup.** The lookup searched one view of the capture and the failure tree showed a later one, so the text could say that no span matched and then list a span that does. The search and the tree now use the same view. `HasSpan`, `HasNoSpan` and `HasSpanCount` do the same; `HasSpanCount` could decide on a count from before a span completed and then list the span in its failure.
- **`SpanTreeOptions.TagKeys`** kept the list it was given, so adding a `null` key to that list after the assignment passed the check and failed the render. The options now keep a copy.

## [0.2.1] - 2026-11-05: worked example, parallel-test guidance

Patch release. No API or behavior change.

### Changed

- **README:** a worked example for one operation traced as a parent span with a child span, scoped to a root activity the test starts (`ChildrenOf(root)`), with the three rules every tracing test follows; a section on parallel tests (the listener is process-wide, so whole-capture assertions see other tests' spans); a section on the test runner's own activity (inside a TUnit test, the code's spans have TUnit's test activity as parent while its HTML report (or another listener on TUnit's activity source) is on, so `IsRoot()` fails for them, and a lower sampling result applies only outside the test's trace or with the report off); a roadmap that lists what 0.2.0 shipped; and a quick start that declares its `ActivitySource`.
- **`SpanCapture` XML docs:** the same parallel-test note.
- **README quick starts** (root and package READMEs) now scope their assertion to a root activity the test starts (`ChildrenOf(root)`) instead of the whole capture, so it cannot pass on another parallel test's span.
- **`IsChildOf`**, **`IsRoot`**, **`SharesTraceWith`**, and **`SpanCapture.ChildrenOf`** documentation now says these relationships are compared by W3C activity IDs (the .NET default) and are not meaningful with hierarchical IDs, in the READMEs and the XML docs.
- **README failure diagnostics** now describes in words what a failed span assertion reports, instead of a verbatim failure text that no longer matches TUnit's output.
- **`ActivitySamplingResult.None`** is now described as creating no activity, so nothing is captured unless another listener samples it (README, package READMEs, and `SpanCapture` XML docs).
- **`SpanCapture.ForSource`** and **`SpanCapture.ForSources`** documentation now describes the sampling-result variants as overloads, with the result as the second parameter of `ForSource` and the first of `ForSources`.
- **README sampling guidance** now says that with TUnit's HTML report on, a result below `PropagationData` is raised to `PropagationData`, while higher results apply to spans outside the test's trace (the report records spans in a known test trace anyway).
- **README rule on creating the capture first** now says that without any listener `StartActivity` returns `null` and the span is not created, and that the capture only collects spans that stop while it is attached.
- **Dependency statement** now says the core `TracingAssertions` has no NuGet dependencies and the adapter depends only on TUnit and the core, in the READMEs and the `TracingAssertions.TUnit` package description.
- **`TracingAssertions`** package README now shows `dotnet add package TracingAssertions` as the install command, with a note that TUnit users install the adapter.
- **`SpanCapture`** documentation now says sampling defaults to `AllDataAndRecorded` and that the overloads accept another result, and `ForSource` now says it matches every source with that name.
- **`SpanAssertions`** summary now lists the kind, root, and event assertions.
- **README** now says adapters for other test frameworks (NUnit, xUnit, MSTest) are not planned.
- **`PackageProjectUrl`** of both packages now points to `https://tracingassertions.dev`.
- **NuGet descriptions** of both packages list the current assertion surface; the core's no longer calls itself a foundation release.
- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.54.0 to 1.80.0.

## [0.2.0] - 2026-06-14: kind, root, event, and count assertions; sampling control

Minor release. Adds span and capture assertions for ASP.NET Core span testing, plus a sampling-control capture overload. Purely additive.

### Added

- **Span assertions:** `Assert.That(span).HasKind(ActivityKind)` (for example `Server` for an inbound request span), `IsRoot()` (no parent), `HasEvent(name)`, and `HasExceptionEvent()` (the OpenTelemetry `"exception"` event). The event assertions list the span's event names on failure.
- **Capture assertions:** `Assert.That(capture).HasNoSpan(operationName)` (the inverse of `HasSpan`, for asserting an operation was never traced) and `HasSpanCount(int)`.
- **`SpanCapture.ForSource(name, ActivitySamplingResult)`** and **`ForSources(ActivitySamplingResult, params string[])`** capture under a chosen sampling result. The existing parameterless forms still force `AllDataAndRecorded`. A lower result (for example `PropagationData`) lets a test exercise code that branches on `Activity.IsAllDataRequested`, with the documented caveat that an activity's effective sampling is the maximum across all active listeners, so this takes effect only when the capture is the sole listener.

## [0.1.2] - 2026-06-06: package description correction

Metadata-only release. No API or behavior change.

### Changed

- `.Because(reason)`: added a README example showing it chained on a span assertion. Inherited from TUnit's base assertion type and has always worked on the generated span assertions; the note makes that explicit.

### Fixed

- Corrected the NuGet package `<Description>`. It described a foundation release carrying only `HasOperationName` and said the full fluent surface "lands in 0.1.0"; the package has shipped the complete surface (operation name, tag existence and value, status, parent/child, same-trace) since 0.1.0. The description now matches the README.

## [0.1.1] - 2026-06-05: documentation refresh

Documentation-only release. No API or behavior change.

### Changed

- Refreshed the README (plain-ASCII punctuation).

## [0.1.0] - 2026-06-04: span-query surface and the full assertion set

Minor release. Completes the foundation surface with multi-source capture, the span-query helpers, and
the tag / status / parent-child / same-trace assertions plus a capture-level `HasSpan`. Purely
additive; the `0.0.1` ApiCompat baseline is preserved.

### Added

- **Core `TracingAssertions`:**
  - `SpanCapture.ForSources(params string[])` captures from any of several named `ActivitySource`s.
  - `SpanCapture.FindByOperationName(name)` returns the first captured span with that operation name.
  - `SpanCapture.FindByOperationNameAndTag(name, tagKey, tagValue)` returns the first captured span
    with that operation name carrying a matching tag (tag value compared by invariant `ToString`).
  - `SpanCapture.ChildrenOf(parent)` returns the captured direct children of a span (same trace,
    `ParentSpanId` equals the parent's `SpanId`).
- **Adapter `TracingAssertions.TUnit`** (generated via `[GenerateAssertion]`):
  - `Assert.That(span).HasTag(key)` asserts a tag is present.
  - `Assert.That(span).HasTagValue(key, value)` asserts a tag's value (compared by invariant
    `ToString`). Named distinctly from `HasTag(key)` so a two-argument call is never silently bound to
    the tag-existence overload.
  - `Assert.That(span).HasStatus(ActivityStatusCode)` asserts the span status.
  - `Assert.That(span).IsChildOf(parent)` asserts a single-hop parent/child relationship in the same
    trace.
  - `Assert.That(span).SharesTraceWith(other)` asserts two spans share a `TraceId`.
  - `Assert.That(capture).HasSpan(operationName)` asserts the capture contains a span with that
    operation name, listing the captured names on failure.

## [0.0.1] - 2026-06-04: foundation release

First published release. It establishes the repository, the CI and release pipeline, and the two
NuGet package identities (`TracingAssertions` core, `TracingAssertions.TUnit` adapter) with a minimal
but real surface. The fuller span-query surface and the broader fluent assertions land in 0.1.0.

### Added

- **Core `TracingAssertions`:** `SpanCapture.ForSource(name)` starts a raw `ActivityListener`
  (sampling `AllDataAndRecorded`) over a single `ActivitySource` and collects stopped
  `System.Diagnostics.Activity` spans into `Captured`; disposing the capture detaches the listener.
  No OpenTelemetry SDK, no exporter pipeline, and no NuGet runtime dependency
  (`System.Diagnostics.DiagnosticSource` is in the shared framework).
- **Adapter `TracingAssertions.TUnit`:** the `HasOperationName` span assertion, generated via TUnit's
  `[GenerateAssertion]` source generator, usable as `await Assert.That(span).HasOperationName("...")`.
- Both packages are AOT-compatible and trimmable, with no runtime reflection in the assertion path.

[unreleased]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.6.1...HEAD
[0.6.1]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.6.0...v0.6.1
[0.6.0]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.5.0...v0.6.0
[0.5.0]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.2.1...v0.3.0
[0.2.1]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.2.0...v0.2.1
[0.2.0]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.1.2...v0.2.0
[0.1.2]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/JohnVerheij/TracingAssertions.TUnit/compare/v0.0.1...v0.1.0
[0.0.1]: https://github.com/JohnVerheij/TracingAssertions.TUnit/releases/tag/v0.0.1
