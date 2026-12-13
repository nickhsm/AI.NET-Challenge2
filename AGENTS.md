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

Backend solution: `backend/TicketService.slnx`, projects `TicketService.API`, `Contracts`, `Domain`, `Infrastructure`, `Shared` and `TicketService.Tests` under `backend/`. Bot solution: `bot/TicketServiceBot.slnx`. No CI yet.

- Build: `dotnet build backend/TicketService.slnx`
- Test: `dotnet test backend/TicketService.slnx`
- Run API: `dotnet run --project backend/TicketService.API`
- Start PostgreSQL: `docker compose -f devstack/docker-compose.yml up -d`
- Apply migrations (see `ConnectionStrings:Default`): `dotnet ef database update --project backend/TicketService.Infrastructure --startup-project backend/TicketService.API`
- Seed GTFS timetable (development only): `POST /api/dev/seed-gtfs`

## Agent skills

Skills live in `.agents/skills/`, pinned to `mattpocock/skills` in `skills-lock.json`. `docs/agents/*.md` is their per-repo config; edit those files directly.

### Issue tracker

Issues and specs live as GitHub issues, managed with `gh`. See `docs/agents/issue-tracker.md`.

### Triage labels

Default five: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: root `GLOSSARY.md` + `docs/adr/`. See `docs/agents/domain.md`.
