# coding-standards

## Agent skills

### Issue tracker

GitHub Issues on `tvrmsmith/coding-standards`, via the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

The five canonical roles, each label string equal to its name. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: `CONTEXT.md` and `docs/adr/` at the repo root. See `docs/agents/domain.md`.

## Rules across languages

A lint rule is one guideline with a half in each language: ESLint (`packages/`), Roslyn (`dotnet/`) and golangci-lint (`go/`). `no-comments` is the model: three halves with the same scope, the same exceptions and the same message, each with its own tests.

When you add or change a rule in one language, add or change its other halves in the same change. When a half is too big for that change, file an issue for it and link the issue from the PR. When a language cannot carry a half, or carries only part of it, record why in that language's rule table (`packages/eslint-config-tvrmsmith/README.md`, `dotnet/README.md`, `go/README.md`), so a missing half reads as a decision.
