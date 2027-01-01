# TicketService

The timetable behind the Teams assistant. Travellers ask about trains and tickets; the assistant holds no business data and asks this service for everything.

## Timetable

**Timetable**:
The published train schedule for a range of dates, imported from the SNCB feed.
_Avoid_: schedule, data, GTFS files

**Station**:
A place travellers name as an origin or destination, such as Lommel or Antwerpen-Centraal.
_Avoid_: stop, city, location

**Neighbouring station**:
A current passenger **Station** directly connected to another by railway track, with no other current passenger **Station** in between. A station still counts on days with no passenger service.

**Estimated neighbouring station**:
A **Station** that appears immediately before or after another **Station** on at least one scheduled passenger **Trip** by rail. This is a timetable-based heuristic, not a representation of real-world track connections: an express **Trip** can skip an intermediate station, and tracks without scheduled service can be missed.

**Platform**:
A track within a **Station** where trains stop. A **Station** has several.
_Avoid_: track, berth, quay

**Trip**:
One scheduled train run in one direction, known to travellers by its train number.
_Avoid_: service, connection, train, run

**StopTime**:
The scheduled arrival and departure of one **Trip** at one **Platform**.
_Avoid_: call, stop

**Upcoming departures**:
Scheduled **Trips** a traveller can board at a **Station**, in order of departure from **Now**.

**Service**:
The calendar identity of a **Trip**, saying which dates it runs.
_Avoid_: schedule, timetable

**ServiceDate**:
One date on which a **Service** runs. Its **Trips** count their times from midnight of that date, so 24:30 already belongs to the next calendar day.

**Now**:
The current date and time in Belgium. The bot supplies it for timetable requests; Ticket changes use the backend's clock.
_Avoid_: server time, current time, clock

**Timetable coverage**:
The first and last date the **Timetable** holds data for. A date outside it is unknown, not empty.
_Avoid_: feed range, data range

**Change time**:
The minimum time a traveller needs to change trains at a **Station**.
_Avoid_: transfer time, connection time, layover

## Journeys

**Journey**:
One way to get from an origin **Station** to a destination **Station** on a date, made of one or more **Legs**.
_Avoid_: connection, itinerary, route, trip

**Leg**:
One **Trip** ridden between two **Stations**, part of a **Journey**.
_Avoid_: ride, segment, hop, stretch

## Accounts

**Account**:
A traveller's identity in TicketService, keyed by email, that an **Account-bound action** belongs to.
_Avoid_: user, profile, login

**Account-bound action**:
An action that belongs to an **Account**, such as buying, viewing or changing tickets.
_Avoid_: authenticated action, protected action

## Tickets

**Ticket**:
An **Account**'s entitlement to travel from one **Station** to another on a specified date, without being tied to a particular **Journey**.
