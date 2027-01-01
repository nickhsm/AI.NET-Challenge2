Project uses main branch with feature branching.

## Language

Agents always write in English, including everything that lands on GitHub: issue bodies, PR descriptions, comments, review bodies and replies, and commit messages.

Dutch text stays untouched. The maintainers write Dutch and it is theirs; never translate, rewrite or "fix" it, and do not switch to Dutch because the surrounding issue or PR happens to be Dutch.

Write prompts sent to the TicketService bot model, tool descriptions, and instructions in tool results in Dutch. Keep tool names, parameter names, and machine-readable values as defined.
Write all traveller-facing replies in Dutch, regardless of the traveller's input language. This includes text and Adaptive Cards rendered directly by application code.

## Model disclaimer (mandatory)

Every agent-generated piece of text that lands on GitHub must end with a blank line and exactly one model line. That includes PR descriptions, issue/PR comments, PR review bodies, review replies, and commit messages only if a human asks for it:

```
AI: <exact model name and version>
```

Use the model actually running the session, e.g. `AI: DeepSeek V4.1 Flash 1017`, `AI: Opus 5.5`, `AI: GPT-6.2 Sol`. One line, last thing in the body, no other text after it. Applies to one-word replies too; never omit it, except in the duplicate-disclaimer case below.

Exception: never duplicate the disclaimer. If a skill already ends the text with a model disclaimer naming the exact model and version, e.g. `Answered with help from an AI: DeepSeek V4.1 Flash 1214`, omit the separate `AI:` line; keep the existing disclaimer as the last line with no other text after it.

PR template shape:

```markdown
<body>

---
AI: <model>
```

## Architecture

Users talk to us through Teams. The bot is provided by the lecturer; we only supply the endpoint.

```
Teams ──► GatewayBot (provided, endpoint set by lecturer)
              └─► TicketServiceBot.API ──► TicketServiceBot.Core ──► OpenAI (API key)
                                                    │  tools
                                                    ▼
                                          TicketService.API (processes the request)
```

- **GatewayBot** is the actual bot registration on the school tenant. Students cannot create bots there, so the lecturer provides it and points its messaging endpoint at our `TicketServiceBot.API` URL.
- **TicketServiceBot.API** receives the Teams activities.
- **TicketServiceBot.Core** runs the conversation and calls OpenAI with an API key. OpenAI may invoke the tools we expose; those tools are the bot's only route to the backend.
- **TicketService.API** handles tool requests — e.g. mapping a journey or buying a ticket. It is the only place that owns data.
- The OpenAI API key never enters the repo: use user secrets or env vars.

Rules: the bot side holds no business data and the backend holds no chat logic. The bot reaches the backend only through tools. `TicketService` keeps its layered architecture with repository pattern: API, Contracts, Domain, Infrastructure, Shared, Agent.

### Bot Core file placement

When adding or moving C# files under `bot/TicketServiceBot.Core/`, choose the folder by responsibility:

- `Conversation/`: chat handling, session state, and request validation or prompts, including ticket purchase and time-window logic.
- `Models/`: data-only journey records.
- `Tools/`: AI-callable tools and their supporting code.
- `AdaptiveCardBuilders/`: Adaptive Card rendering.
- Project root: dependency injection and project-wide setup.

Before committing, check every added or moved C# file in the diff against this layout. Match its namespace to its folder, update references, and run `dotnet test bot/TicketServiceBot.slnx`.

## Repo state

Backend solution: `backend/TicketService.slnx`, projects `TicketService.API`, `Contracts`, `Domain`, `Infrastructure`, `Shared` and `TicketService.Tests` under `backend/`. Bot solution: `bot/TicketServiceBot.slnx`, projects `TicketServiceBot.API` (Teams endpoint) and `TicketServiceBot.Core` (agent, OpenAI, tools). CI runs in `.github/workflows/ci.yml` on every pull request and push to `main`.

- Build: `dotnet build backend/TicketService.slnx`
- Build bot: `dotnet build bot/TicketServiceBot.slnx`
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
