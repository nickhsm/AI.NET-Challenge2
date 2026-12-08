Project uses main branch with feature branching.

Agents speak English. Maintainers will use Dutch.

## Model disclaimer (mandatory)

Every agent-generated piece of text that lands on GitHub must end with a blank line and exactly one model line. That includes PR descriptions, issue/PR comments, PR review bodies, review replies, and commit messages only if a human asks for it:

```
AI: <exact model name and version>
```

Use the model actually running the session, e.g. `AI: DeepSeek V4.1 Flash 1017`, `AI: Opus 5.5`, `AI: GPT-6.2 Sol`. One line, last thing in the body, no other text after it. Applies to one-word replies too; never omit it.

PR template shape:

```markdown
<body>

---
AI: <model>
```

The backend uses a layered architecture with repository pattern. It has API, Contracts, Domain, Infrastructure, Shared, Agent.

## Repo state

No solution, project files, or CI yet: this is a fresh scaffold holding only `AGENTS.md`, `docs/agents/`, and `.agents/skills/`. There is nothing to build or test. When the first `.sln`/`.csproj` lands, add the real build/test/lint commands and project layout here instead of guessing.

## Agent skills

Skills live in `.agents/skills/`, pinned to `mattpocock/skills` in `skills-lock.json`. `docs/agents/*.md` is their per-repo config; edit those files directly.

### Issue tracker

Issues and specs live as GitHub issues, managed with `gh`. See `docs/agents/issue-tracker.md`.

### Triage labels

Default five: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: root `GLOSSARY.md` + `docs/adr/`. See `docs/agents/domain.md`.
