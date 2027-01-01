# Ticket-card gateway assumptions

The bot API returns a single `Reply` string. The existing journey-card integration
uses an Adaptive Card JSON object in that string; the lecturer-provided
GatewayBot itself is not in this repository.

Multiple attachments and Adaptive Card button handling have **not** been
verified with the lecturer's GatewayBot. Until they can be tested, ticket lists
use one card with a section per ticket, and the traveller requests the next
page by typing `volgende tickets` (or `next tickets`). This is a conservative
fallback, not a claim that the gateway cannot support multiple cards or buttons.

Confirm rendering and gateway behavior in Teams when the lecturer's gateway is
available.
