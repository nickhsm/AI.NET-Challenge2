# The bot owns "now", the backend folds yesterday's late trains into today

The backend has no clock: it answers for the date and time it is asked about. So the bot asks its `currentDateTime` tool for the date and time in Belgium and passes the time as `departAfter` when a traveller wants the next train. Because the feed keeps late-night **Trips** on their **ServiceDate** (times run to 34:xx, so Monday's 25:22 is the 01:22 train), a journey query also loads the previous service date and shifts its calls past 24:00 onto the requested day. Without that, "next train" at 01:22 answers with the first morning train.

## Considered Options

- **Let the model pass a GTFS service date and merge two answers.** Rejected: it puts timetable arithmetic in the prompt, where the model already failed at it, and produces two separate `total` counts.
- **The backend assumes "now" from its own clock.** Rejected: the process time zone is not the traveller's, and a query for a future date has no "now" at all.
- **Accept the post-midnight gap.** Rejected: after a night out the next train is the question people actually ask.

## Consequences

- Ticket date changes are an exception: the backend uses its own trusted clock converted to Belgian time to reject past tickets and dates, and to check remaining departures when changing to today. It does not trust a caller-supplied time.
- Every journey query loads one extra service date and scans its calls, so roughly double the rows for the requested day. ADR-0001 already accepts a per-request scan of the timetable.
- The bot's clock is trusted to the second; a skewed host skews "next train" by the same amount.
- A **Service** that runs on both days is loaded once for each **ServiceDate**, so its previous-day occurrence after midnight and its same-day late-night occurrence are separate departures.
