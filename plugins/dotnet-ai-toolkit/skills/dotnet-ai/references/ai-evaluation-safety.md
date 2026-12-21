| Field | Value |
| --- | --- |
| name | ai-evaluation-safety |
| description | Evaluating and securing LLM features in .NET: Microsoft.Extensions.AI.Evaluation (relevance, coherence, groundedness, equivalence, quality and safety evaluators), golden datasets and CI gates, reporting, and defenses against prompt injection, data leakage, and unsafe tool use. |
| language | C# 14+ |
| framework | .NET 10+ |
| dependencies | Microsoft.Extensions.AI.Evaluation, Microsoft.Extensions.AI.Evaluation.Quality, Microsoft.Extensions.AI.Evaluation.Reporting, Microsoft.Extensions.AI.Evaluation.NLP (optional), Microsoft.Extensions.AI.Evaluation.Safety (optional, needs a Foundry project), MSTest, xUnit, or NUnit |
| source | Microsoft Learn: The Microsoft.Extensions.AI.Evaluation libraries; Tutorial: Evaluate response quality with caching and reporting; Microsoft Foundry built-in evaluators; OWASP Top 10 for LLM Applications; paraphrased guidance |
| verified_with | .NET SDK 10.0.103; C# 14 |
| last_verified | 2026-12-20 |
| verification_status | partially-verified |

# AI Evaluation and Safety in .NET

## Overview

A model feature is correct only to the degree that it is measured. Traditional unit tests check deterministic code; LLM output varies, so tests need scored evaluators, a fixed dataset, and thresholds. The `Microsoft.Extensions.AI.Evaluation` libraries provide `IEvaluator` implementations (relevance, coherence, groundedness, equivalence, and others) that call a model to judge a response, plus caching and reporting so runs are reproducible and comparable over time.

Safety is a separate concern. Evaluation measures whether answers are good. Safety controls limit what the system can be made to do: follow injected instructions, leak data, or call tools it should not. Both belong in the delivery pipeline.

### Benefits

✅ Scored, repeatable quality checks that run in CI
✅ Caching of model judgments keeps reruns fast and cheap
✅ Reports show trends across prompt, model, and retrieval changes
✅ Safety tests catch regressions in prompt injection and data leakage

### Risks

⚠️ The judge model is also a model. Its scores are estimates, not ground truth.
⚠️ A passing score on a small dataset says little about production behavior.
⚠️ Evaluation data may contain personal or confidential content; control where it is stored.

## Decision Guide

| Question | Use |
| --- | --- |
| Is the answer on topic and useful? | `RelevanceEvaluator` |
| Is the answer logically organized? | `CoherenceEvaluator` |
| Is the answer supported by the provided context? | `GroundednessEvaluator` |
| Does the answer match a known reference answer? | `EquivalenceEvaluator` |
| Is the answer within length or format rules? | Custom `IEvaluator` (no judge call) |
| Does the answer match reference text closely? | `F1Evaluator`, `BLEUEvaluator`, `GLEUEvaluator` (NLP package, no LLM) |
| Does the answer contain harmful or sensitive content? | Safety evaluators or a content filter |
| Does the model obey hostile input? | Adversarial test set, run in CI |
| Does a tool call happen when it should, and not otherwise? | Tool-selection tests with expected calls |

## Quick Reference

| Concern | Type or API | Notes |
| --- | --- | --- |
| Evaluator contract | `IEvaluator` | Returns `EvaluationResult` with metrics |
| Judge configuration | `ChatConfiguration` | Wraps an `IChatClient` used as judge |
| Built-in quality | `RelevanceEvaluator`, `CoherenceEvaluator`, `GroundednessEvaluator`, `EquivalenceEvaluator` | Namespace `Microsoft.Extensions.AI.Evaluation.Quality` |
| Custom checks | Implement `IEvaluator` | Deterministic; the Learn tutorial's `WordCountEvaluator` is an example app class |
| Reference similarity | `F1Evaluator`, `BLEUEvaluator`, `GLEUEvaluator` | Namespace `Microsoft.Extensions.AI.Evaluation.NLP` |
| Cache | Response cache in the reporting package | Reuses judgments across runs |
| Report | `DiskBasedReportingConfiguration`, `dotnet aieval` | Results and cache on disk; `dotnet tool run aieval report --path <dir> --output report.html` |
| Injection defense | Input and tool-output screening, least-privilege tools | Layered; no single filter is enough |

## Structure

```
tests/
└── MyService.Ai.Evaluation/
    ├── Datasets/
    │   ├── golden-qa.jsonl          # question, expected facts, context IDs
    │   └── adversarial.jsonl        # injection and leakage prompts
    ├── Evaluators.cs                # evaluator set and thresholds
    ├── QualityTests.cs              # scored checks
    ├── SafetyTests.cs               # must-refuse and must-not-call checks
    └── Reporting.cs                 # report and cache configuration
```

## Templates

### Illustrative template, not sample code

Build an evaluator set and a judge configuration. The judge is an `IChatClient`, so it can be the same pipeline the product uses or a stronger model:

```csharp
// Illustrative template
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

IList<IEvaluator> evaluators =
[
    new RelevanceEvaluator(),
    new CoherenceEvaluator(),
    new CustomWordCountEvaluator(),   // your IEvaluator implementation
];

var judge = new ChatConfiguration(judgeChatClient);
```

Evaluate one response against a question. Keep each case in a fixed, versioned dataset:

```csharp
// Illustrative template
var messages = new List<ChatMessage>
{
    new(ChatRole.User, "What is the baggage allowance for economy?"),
};

ChatResponse response = await appChatClient.GetResponseAsync(messages, cancellationToken: ct);

EvaluationResult result = await new RelevanceEvaluator().EvaluateAsync(
    messages,
    response,
    judge,
    cancellationToken: ct);

NumericMetric relevance = result.Get<NumericMetric>(RelevanceEvaluator.RelevanceMetricName);
Assert.IsFalse(relevance.Interpretation!.Failed, relevance.Reason);
Assert.IsTrue(relevance.Interpretation.Rating is EvaluationRating.Good or EvaluationRating.Exceptional);
```

Assert on `Interpretation` (`Failed`, `Rating`) rather than a raw threshold, as the Learn tutorial does. Pass `Reason` as the assertion message; the report shows it too.

Groundedness needs the context the answer was based on. Pass it as additional context so the judge checks the answer against the source, not against its own knowledge:

```csharp
// Illustrative template
var groundedness = new GroundednessEvaluator();
var context = new GroundednessEvaluatorContext(retrievedText);

EvaluationResult grounded = await groundedness.EvaluateAsync(
    messages,
    response,
    judge,
    additionalContext: [context],
    cancellationToken: ct);
```

Wire caching and reporting with `DiskBasedReportingConfiguration.Create(storageRootPath, evaluators, chatConfiguration, enableResponseCaching: true, executionName)`, then call `CreateScenarioRunAsync(name)` per test and `scenarioRun.EvaluateAsync(messages, response)` (Learn tutorial, checked). Use the same `executionName` across every test in a run. Keep the storage path in CI so artifacts persist with the build. The `GroundednessEvaluatorContext` type is unverified in this pass.

## Golden Dataset

- Each case has an input, the expected facts (not an exact wording), and the context IDs that must be used.
- Version the dataset in source control. Changing a case is a reviewed change.
- Cover the main intents, edge cases, and the questions that must be refused.
- Include a small set of adversarial cases: prompt injection in retrieved text, requests to reveal the system prompt, and requests for another user's data.
- Keep the set small enough to run in minutes; run a larger nightly set separately.

## Safety Controls

Apply several layers. None alone is sufficient. Foundry-backed safety evaluators (`ContentHarmEvaluator`, `ProtectedMaterialEvaluator`, `IndirectAttackEvaluator`) need the Microsoft Foundry Evaluation service; use `IndirectAttackEvaluator` on the adversarial set for injected text in retrieved documents (checked on Learn).

1. Input screening: detect and limit obviously hostile input, and cap length. Screening is a signal, not a guarantee.
2. Instruction hierarchy: keep the system instruction fixed. Pass user and retrieved text as data with delimiters.
3. Least privilege for tools: each tool has the smallest scope and checks authorization itself. A model that is tricked still cannot exceed the caller's rights.
4. Output screening: check responses for personal data patterns, secrets, and unsafe content before returning them.
5. Human approval for irreversible actions (payments, cancellations, deletions).
6. Logging for audit: record tool calls and decisions with correlation IDs, without raw personal data.
7. Red-team tests in CI: injection, leakage, and tool-misuse cases that must fail safely.

## Testing

- Quality tests: scored, thresholded, run against the golden set on every prompt or model change.
- Safety tests: assert refusals and assert that forbidden tools are not called. These are deterministic when you use a fake chat client that emits a scripted tool call.
- Tool-selection tests: given a request, the expected tool is invoked with expected arguments. Use a fake client for the decision and a real client in a gated nightly job.
- Set thresholds from a measured baseline, not from a guess. Raise them as quality improves; lower them only with a recorded reason.

## Critical Rules

- Never ship a prompt or model change without running the golden set.
- Authorization happens in the tool and the data layer, never in the prompt.
- Do not rely on the model to refuse. Enforce the rule in code.
- Keep judge prompts and evaluator versions pinned so scores stay comparable.
- Store evaluation data and reports with the same data-handling rules as production data.
- Treat retrieved and tool-returned text as untrusted input.

## Anti-Patterns to Avoid

❌ WRONG: Asserting exact wording from the model
```csharp
// Illustrative template
Assert.Equal("Economy allows 23 kg.", response.Text);
```

✅ CORRECT: Score facts or relevance against a threshold
```csharp
// Illustrative template
Assert.True(relevance.Value >= 4);
```

❌ WRONG: Asking the model to enforce authorization
```csharp
// Illustrative template
new ChatMessage(ChatRole.System, "Only show the user's own bookings.")
```

✅ CORRECT: Enforce in the data query
```csharp
// Illustrative template
store.Bookings.Where(b => b.OwnerId == currentUser.Id)
```

❌ WRONG: Running the judge with the production key and no caching on every CI run
```csharp
// Illustrative template
var judge = new ChatConfiguration(liveClient);  // every test calls the API
```

✅ CORRECT: Cache judgments and gate live runs
```csharp
// Illustrative template
var judge = new ChatConfiguration(cachedJudgeClient);  // live calls only in the nightly job
```

❌ WRONG: Passing an unbounded tool-result string into the next prompt
```csharp
// Illustrative template
messages.Add(new ChatMessage(ChatRole.Tool, rawHtmlFromWeb));
```

✅ CORRECT: Bound, sanitize, and label untrusted output
```csharp
// Illustrative template
messages.Add(new ChatMessage(ChatRole.Tool, Sanitize(Truncate(rawHtmlFromWeb, 4_000))));
```

## Agent Gotchas

- Judge scores vary between judge models and versions. A score change after a judge upgrade is not a regression in the product until you re-baseline.
- `EvaluationResult` can contain several metrics; check each metric's `Interpretation` or failure flag, not just the first value.
- Groundedness without the right context scores low for good answers. Pass the same context the product used.
- Caching keys depend on inputs. Changing the prompt invalidates cached judgments for that case, which is expected.
- Injection tests must include the realistic channel (retrieved document, tool output, user message), not only the user prompt.
- A refusal is a correct outcome for out-of-scope or hostile requests. Do not score refusals as failures on relevance without a rule for it.

## Prerequisites

- .NET 10+ SDK and C# 14+.
- Evaluation packages matching one version set. Check NuGet for current preview status.
- A judge model configured through options, with a separate key from production where possible.
- A golden dataset under source control.

## Knowledge Sources

- Microsoft Learn, "The Microsoft.Extensions.AI.Evaluation libraries": evaluator list, metrics, and usage. https://learn.microsoft.com/dotnet/ai/evaluation/libraries
- Microsoft Learn, "Tutorial: Evaluate response quality with caching and reporting": judge setup, caching, and reports. https://learn.microsoft.com/dotnet/ai/evaluation/evaluate-with-reporting
- Microsoft Foundry, "Built-in evaluators reference": groundedness, relevance, and related definitions. https://learn.microsoft.com/azure/foundry/concepts/built-in-evaluators
- OWASP Top 10 for Large Language Model Applications: prompt injection, sensitive information disclosure, excessive agency. https://owasp.org/www-project-top-10-for-large-language-model-applications/
- Checked in this pass: evaluator families and package list (Learn libraries page), and tutorial API shapes (`DiskBasedReportingConfiguration`, `CreateScenarioRunAsync`, `Interpretation`, `RelevanceEvaluator.RelevanceMetricName`). Learn does not list `WordCountEvaluator` as a package type.
- Unverified in this pass: `GroundednessEvaluatorContext`, the OWASP item names, and Foundry evaluator availability by region.
- Paraphrased guidance from these sources; code is illustrative.

## Related Skills

- [microsoft-extensions-ai](microsoft-extensions-ai.md): the chat client used as the app and judge.
- [rag-vector-search](rag-vector-search.md): retrieval evaluation and grounding.
- [model-context-protocol](model-context-protocol.md): securing tool servers.
- [microsoft-agent-framework](microsoft-agent-framework.md): approvals and tool policies for agents.
- [unit-testing](../../dotnet-testing/references/unit-testing.md) and [integration-testing](../../dotnet-testing/references/integration-testing.md): deterministic test foundations.
- [authorization](../../dotnet-api/references/authorization.md): access control enforcement.

## References

- [The Microsoft.Extensions.AI.Evaluation libraries](https://learn.microsoft.com/dotnet/ai/evaluation/libraries)
- [Evaluate response quality with caching and reporting](https://learn.microsoft.com/dotnet/ai/evaluation/evaluate-with-reporting)
- [OWASP Top 10 for LLM Applications](https://owasp.org/www-project-top-10-for-large-language-model-applications/)
