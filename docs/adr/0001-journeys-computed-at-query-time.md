# Journeys are computed from the timetable on every query

When the assistant is asked whether a train runs from one station to another on a date, the backend searches the imported **Timetable** per request instead of keeping a precomputed index of journeys. The search reads the **ServiceDates** of the requested date, tries direct **Trips** first, and only widens to one, two, then up to four changes when nothing shallower exists — except when a `departAfter` time is given, where deeper searches still run to keep connections that leave before the earliest journey found; every change is bounded by the **Station**'s **Change time**. Answers carry the requested search date and local leg date-times, not the GTFS service date: a train that leaves Monday 23:30 and arrives Tuesday 01:10 is still Monday's train when Monday is searched, while a Monday service departing 24:30 and folded into Tuesday's search (ADR-0002) carries Tuesday's date. If callers need the actual service date, expose it per leg. Results are returned in departure order with an optional `limit`, and a `total` so the assistant can say "17 connections, here are the first 10".

## Considered Options

- **Precomputed connection index.** Rejected: the feed is a static 8 MB download that is reseeded on demand, so an index would add a build step, invalidation on reseed, and a schema to maintain, to replace a search that scans roughly 50k stop times in milliseconds.
- **Only the earliest journey.** Rejected: on a regular-interval line it answers "05:46" and hides the sixteen trains after it.
- **Pareto dominance filtering of the results.** Rejected: any dominance rule collapses an hourly line — later departures also arrive later, so only the first survives. The optional departure/arrival filters and the `limit` express what a traveller wants instead.
- **Repository returning `Contracts` DTOs, or EF entities with navigation properties.** Rejected: a journey is not a row of any table, so this would either teach `Infrastructure` the HTTP contract or push leg reconstruction — and its change-time rules — into the API mapper. The repository returns `JourneyResult`/`LegResult` from `Infrastructure/Models` and the API maps them to `Contracts`.

## Consequences

- A reseeded feed or a changed `MinChangeTime` changes answers immediately; nothing is cached.
- Deep searches cost more and only run when nothing shallower matches or when a `departAfter` time is given.
- The bot has to ask its `currentDateTime` tool before quoting a date; the backend has no idea what "next Monday" means.
