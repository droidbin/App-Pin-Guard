---
name: test-driven-development
description: Red-green-refactor development. Use when implementing any logic, fixing any bug, or changing any behavior. Write the failing test first and change the code second, never the change alone.
---

# Test-Driven Development

Write a failing test before the code that makes it pass. For bug fixes, reproduce the bug with a test before fixing it. "Seems right" is not done; tests are proof.

**When NOT to use:** pure configuration, documentation or static content changes with no behavioral impact.

## Use This Repository's Commands

App-Pin-Guard uses xUnit on .NET 8 (`tests/UnitTests/UnitTests.csproj`). Follow neighboring tests for location, naming and fixtures.

```powershell
# Focused test during the loop
dotnet test tests/UnitTests/UnitTests.csproj --filter "FullyQualifiedName~ClassName.MethodName"

# Full suite before completion (same as CI)
dotnet test tests/UnitTests/UnitTests.csproj -c Release
```

## The Cycle

```
RED: write a test that fails -> GREEN: minimal code to pass -> REFACTOR: clean up, tests stay green -> repeat
```

1. **RED** - Write the test first. It must fail, and fail for the expected reason. A test that passes immediately proves nothing.
2. **GREEN** - Write the minimum code that makes it pass. Do not over-engineer.
3. **REFACTOR** - With tests green, extract shared logic, improve names, remove duplication. Re-run tests after each step.

```csharp
// Illustrative: use the real types and fixtures of this repo.
[Fact]
public void Verify_CorrectPin_ReturnsTrue()
{
    var hasher = new PinHasher();
    var hash = hasher.Hash("1234");

    Assert.True(hasher.Verify("1234", hash));
}
```

## Prove-It Pattern (Bug Fixes)

Do not start by fixing. Start by reproducing:

1. Write a test that demonstrates the bug
2. Run it - it FAILS (bug confirmed)
3. Implement the fix
4. Run it - it PASSES (fix proven)
5. Run the full suite (no regressions)

## Test Pyramid and Sizes

Most tests should be small and fast; fewer at higher levels.

| Size | Constraints | Example in this repo |
|---|---|---|
| Small (~80%) | One process, no I/O, no network | hashing, policy parsing, version comparison |
| Medium (~15%) | Local files/registry in temp locations, no external services | policy store save/load, secure staging |
| Large (~5%) | Real installer, elevation, VM | install/upgrade checks, VM verification |

- Pure logic with no side effects -> small unit test
- Crosses a boundary (file system, registry, process) -> medium test with isolated temp state
- Critical end-to-end flow -> large test, critical paths only

## Writing Good Tests

**Test state, not interactions.** Assert on the outcome, not on which internal methods were called. Interaction-based tests break on refactors even when behavior is unchanged.

**DAMP over DRY.** Each test should read like a specification and tell a complete story. Duplication in tests is fine when it keeps each test understandable on its own.

**Prefer real implementations over mocks.** Order of preference: real implementation -> fake (in-memory) -> stub (canned data) -> mock (verifies calls). Mock only where the real dependency is slow, non-deterministic, or has side effects you cannot control. For crash or rollback behavior, exercise the real boundary: an injected exception is not process termination.

**Arrange-Act-Assert.**

```csharp
// Illustrative: use the real types and fixtures of this repo.
[Fact]
public void IsLocked_AfterMaxFailedAttempts_ReturnsTrue()
{
    // Arrange
    var guard = new AttemptGuard(maxAttempts: 3);

    // Act
    for (var i = 0; i < 3; i++) guard.RecordFailure();

    // Assert
    Assert.True(guard.IsLocked);
}
```

**One concept per test.** Separate tests for "rejects empty PIN", "trims input", "enforces max length" rather than one `ValidatesPin` test.

**Descriptive names.** `Method_Condition_ExpectedResult` (for example `Load_MissingFile_ReturnsDefaultPolicy`), not `Test1` or `Works`.

## Anti-Patterns

| Anti-pattern | Problem | Fix |
|---|---|---|
| Testing implementation details | Breaks on refactor | Test inputs and outputs |
| Flaky tests (timing, order) | Erodes trust | Deterministic asserts, isolated state |
| Shared temp paths / registry keys | Tests pass alone, fail together | Unique temp dir per test, clean up in `Dispose` |
| Testing framework code | Wasted effort | Test only your code |
| Mocking everything | Green tests, broken product | Real > fake > stub > mock |

## Common Rationalizations

| Rationalization | Reality |
|---|---|
| "I'll write tests after the code works" | You won't, and after-the-fact tests check implementation, not behavior. |
| "Too simple to test" | Simple code grows. The test documents expected behavior. |
| "I tested it manually" | Manual checks do not persist. |
| "It's just a prototype" | Prototypes become production code. |
| "Let me run the tests again to be sure" | Re-running unchanged code adds nothing. Re-run after edits. |

## Red Flags

- Code written without a corresponding test
- Tests that pass on the first run (they may not test what you think)
- "All tests pass" when no tests actually ran (check the test count)
- Bug fixes without a reproduction test
- Vague test names
- Skipped or disabled tests to make the suite pass (`Skip = "..."`)

## Verification

- [ ] Every new behavior has a test
- [ ] Bug fixes include a reproduction test that failed before the fix
- [ ] `dotnet test tests/UnitTests/UnitTests.csproj -c Release` passes
- [ ] Test names describe the behavior verified
- [ ] No tests skipped or disabled

---
Based on addyosmani/agent-skills (MIT License, Copyright (c) 2025 Addy Osmani). Condensed and adapted for App-Pin-Guard (.NET / C#).
