---
name: code-review-and-quality
description: Five-axis code review (correctness, readability, architecture, security, performance). Use before merging any change, when reviewing a diff or pull request, or when evaluating code written by yourself, another agent or a human.
---

# Code Review and Quality

Every change gets reviewed before merge. **Approval standard:** approve when the change clearly improves overall code health, even if it is not perfect. Do not block a change because it differs from how you would have written it.

## The Five Axes

### 1. Correctness
- Matches the task or spec?
- Edge cases handled (null, empty, boundary values)? Error paths, not just the happy path?
- Tests pass, and do they test the right things?
- Off-by-one errors, race conditions, state inconsistencies?

### 2. Readability and Simplicity
- Descriptive names consistent with project conventions (no bare `temp`, `data`, `result`)?
- Straightforward control flow; no "clever" tricks?
- Could it be done in fewer lines? Are abstractions earning their complexity?
- Dead code: unused variables, compat shims, commented-out code?
- A new conditional bolted onto an unrelated flow is a design smell, not a nit.

### 3. Architecture
- Follows existing patterns? If a new one, is it justified?
- Clean boundaries between Shared, Service, LaunchGate, WindowAgent, UI and Installer?
- Duplication that should use an existing canonical helper?
- Does a refactor reduce complexity or just relocate it? Prefer the version where branches, modes or layers disappear.
- Feature-specific logic leaking into a shared module?
- Explicit type boundaries; no silent fallbacks or gratuitous nullable/casts papering over an unclear invariant.

### 4. Security
Especially important for a PIN/lock app:
- Input validated at boundaries (IPC, files, registry, command line)?
- PINs and secrets never logged, never stored in plain text, kept out of version control?
- Elevation and permission checks in place; no writable-by-user paths used by elevated code?
- Update/installer files verified before use (signature, hash, protected staging)?
- External data (network responses, config files, logs) treated as untrusted?
- New dependencies from trusted sources with no known vulnerabilities?

### 5. Performance
- Unbounded loops or unbounded reads?
- Blocking I/O on the UI thread that should be async?
- Polling where an event would do; large allocations in hot paths?

## Structural Remedies

When flagging a structural problem, propose the move:
- Replace a conditional chain with a typed model or explicit dispatcher
- Collapse duplicate branches into one flow
- Separate orchestration from business logic
- Move feature logic out of a shared module into its owner
- Reuse the canonical helper instead of a near-duplicate
- Delete a pass-through wrapper; extract a helper or split a large file

## Change Sizing

- ~100 lines changed: good. ~300: acceptable if one logical change. ~1000: split it.
- Watch file size too: around 1000 total lines in one file is a signal to decompose before adding more.
- Keep refactoring and new behavior in separate changes.

## Change Descriptions

First line: short, imperative, standalone ("Stage elevated updates in a protected folder", not "Fix bug"). Body: what changes and why, decisions not visible in the code, known shortcomings.

## Review Process

1. **Understand the context** - what is the change for, what behavior should change?
2. **Review the tests first** - do they exist, test behavior, cover edge cases, have descriptive names? Would they catch a regression? Check by experiment: invert one condition the change adds, run the focused tests, restore the file. A mutation that stays green is a finding: name the missing test.
3. **Review the implementation** - walk each changed file through the five axes.
4. **Categorize findings** - check each one against callers, guards and tests before reporting; drop it if they rule it out. Label pre-existing defects separately from regressions this change introduces. Zero findings is a valid result; do not invent one.
5. **Verify the verification** - what tests ran, did the build pass, was it tried manually (UI, elevation, installer)? Before running tests yourself, confirm the working copy is clean and matches the reviewed revision, and name that revision in the review.

### Severity Labels

| Prefix | Meaning |
|---|---|
| *(none)* | Required before merge |
| **Critical:** | Blocks merge: security hole, data loss, broken functionality |
| **Nit:** | Minor, optional |
| **Optional:** / **Consider:** | Suggestion |
| **FYI** | Information only |

Lead with what matters: correctness and security first, then structure, then everything else. One structural problem outweighs ten nits.

## Dead Code Hygiene

After a refactor, list code that is now unused and **ask before deleting** it. Do not leave it, and do not silently remove things you are unsure about.

## Honesty in Review

- No rubber-stamp "LGTM" without evidence of review.
- Do not soften real bugs; quantify impact when possible.
- Push back on approaches with clear problems and propose alternatives.
- Defer gracefully when the author has fuller context. Comment on code, not people.

## Dependency Discipline

Before adding a dependency: can the BCL or existing code do it? Is it maintained, small, vulnerability-free (`dotnet list package --vulnerable`), and license-compatible? For upgrades: read the changelog, upgrade one package per change, verify with a green suite before and after, and review transitive changes.

## Review Checklist

```markdown
## Review: [change title] @ [revision]
- [ ] Context: I understand what and why
- [ ] Correctness: matches task, edge/error paths, tests adequate
- [ ] Readability: clear names, simple logic, no dead code
- [ ] Architecture: existing patterns, right layer, reduces complexity
- [ ] Security: no secrets/PIN leaks, input validated, elevation safe
- [ ] Performance: no unbounded work, UI thread not blocked
- [ ] Verification: `dotnet test` passes, `dotnet build` succeeds, manual check if needed
- Verdict: Approve / Request changes
```

## Common Rationalizations

| Rationalization | Reality |
|---|---|
| "It works, good enough" | Unreadable or insecure working code is compounding debt. |
| "I wrote it, so it's correct" | Authors are blind to their own assumptions. |
| "We'll clean it up later" | Later rarely comes. Require it before merge. |
| "AI-generated code is probably fine" | It needs more scrutiny: confident and plausible even when wrong. |
| "Tests pass, so it's good" | Tests miss architecture, security and readability problems. |
| "It's just a version bump" | A bump is a behavior change you did not write. |

## Red Flags

- Review that only checks whether tests pass
- Findings without severity labels
- Bug fix without a regression test
- Refactor that moves code without reducing concepts
- Growing an already-large file instead of decomposing it
- Near-duplicate of an existing helper; feature logic in a shared module
- Bulk dependency bumps without changelog review

## Verification

- [ ] All Critical and Required findings resolved or explicitly deferred with reason
- [ ] Tests pass and build succeeds
- [ ] Verification story documented (what changed, how it was checked)

---
Based on addyosmani/agent-skills (MIT License, Copyright (c) 2025 Addy Osmani). Condensed and adapted for App-Pin-Guard (.NET / C#).
