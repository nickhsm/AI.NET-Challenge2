# Does the Teams sender identity reach `TicketServiceBot.API`?

Research for wayfinder ticket #21. Sources checked on 2026-12-15.

## Short answer

**No, not today.** The only HTTP contract in this repo is `POST /api/chat` taking `SessionId` and `Message` and returning `Reply`. It has no field for the Teams sender, no Teams/Bot Framework activity endpoint, and no bot SDK package that would deserialize one. Whether the lecturer's GatewayBot *could* forward `from.id` / `from.aadObjectId` (or what it currently puts in `SessionId`) is **not knowable from this repo**; it depends on the lecturer-provided GatewayBot, which has no source, config, or sample payload here.

## What the repo actually contains

- `bot/TicketServiceBot.API/Controllers/ChatController.cs:14-27` exposes only `[HttpPost]` on `[Route("api/chat")]`. It passes `request.SessionId` and `request.Message` to `AgentChatService.GetChatResponseAsync` and returns `{ Reply }`.
- `bot/TicketServiceBot.API/Models/ChatRequestDto.cs:5-11` has exactly two required properties: `SessionId` (string) and `Message` (string). There is no sender, `from`, `conversation`, `tenant`, or activity field.
- `bot/TicketServiceBot.API/Models/ChatResponseDto.cs:3-6` has only `Reply`.
- `bot/TicketServiceBot.Core/AgentChatService.cs:10,17-34` uses `sessionId` only as the dictionary key for an `AgentSession`; it is not interpreted as a user identity and is not passed to the agent or tools as a sender key.
- `bot/TicketServiceBot.API/TicketServiceBot.API.csproj:10-16` references only `Microsoft.AspNetCore.OpenApi` and `TicketServiceBot.Core`; there is no `Microsoft.Bot.*` / Teams SDK / Agents SDK webhook package. `Program.cs:9-21` registers controllers and maps them; it maps no bot messaging/activity endpoint.
- `AGENTS.md:30-41` says GatewayBot is the actual bot registration provided by the lecturer, with its messaging endpoint pointed at our `TicketServiceBot.API` URL, and that `TicketServiceBot.API` "receives the Teams activities". That description does **not** match the code: our API receives a custom `{ sessionId, message }` JSON body, not a Teams `Activity`. Treat the AGENTS.md wording as architecture intent, not as the wire contract.
- No gateway code, gateway config, captured request, or Teams activity sample exists anywhere in the repo.

So by contract, the sender identity is dropped at the boundary before `ChatController` sees it. The only way it could currently arrive is if GatewayBot encodes it inside `SessionId`, and nothing in the repo documents or tests that. `SessionId` could be a conversation ID, a per-user ID, or something else.

## What a Teams message activity carries

Teams posts an `Activity` JSON object to the agent's single messaging endpoint when a user sends a message ([Conversations with an Agent - Teams](https://learn.microsoft.com/en-us/microsoftteams/platform/bots/how-to/conversations/conversation-basics), "Receive a message activity"). The documented personal-chat message example includes:

```json
{
  "type": "message",
  "id": "1485983408511",
  "serviceUrl": "https://smba.trafficmanager.net/amer/",
  "channelId": "msteams",
  "from": {
    "id": "29:1XJKJMvc5GBtc2JwZq0oj8tHZmzrQgFmB39ATiQWA85gQtHieVkKilBZ9XHoq9j7Zaqt7CZ-NJWi7me2kHTL3Bw",
    "name": "Megan Bowen",
    "aadObjectId": "7faf8ab2-3d56-4244-b585-20c8a42ed2b8"
  },
  "conversation": {
    "conversationType": "personal",
    "id": "a:17I0kl9EkpE1O9PH5TWrzrLNwnWWcfrU7QZjKR0WSfOpzbfcAg2IaydGElSo10tVr4C7Fc6GtieTJX663WuJCc1uA83n4CSrHSgGBj5XNYLcVlJAs2ZX8DbYBPck201w-"
  },
  "recipient": {
    "id": "28:c9e8c047-2a74-40a2-b28a-b162d5f5327c",
    "name": "Teams TestAgent"
  },
  "text": "Hello Teams TestAgent...",
  "channelData": {
    "tenant": { "id": "72f988bf-86f1-41af-91ab-2d7cd011db47" }
  }
}
```

The same page states that Teams sends this JSON to the agent's messaging endpoint and allows only one endpoint for messaging ([Conversations with an Agent - Teams](https://learn.microsoft.com/en-us/microsoftteams/platform/bots/how-to/conversations/conversation-basics)). That endpoint belongs to GatewayBot, not to `TicketServiceBot.API`, unless GatewayBot forwards it.

The Bot Framework `ChannelAccount` schema (the `from` / `recipient` shape) defines:

- `id` — "Channel id for the user or bot on this channel" (example `29:...` in Teams). See [ChannelAccount Class](https://learn.microsoft.com/en-us/dotnet/api/microsoft.bot.schema.channelaccount?view=botbuilder-dotnet-stable) and [Bot Framework Connector REST API reference](https://learn.microsoft.com/en-us/azure/bot-service/rest-api/bot-framework-rest-connector-api-reference?view=azure-bot-service-4.0).
- `aadObjectId` — "This account's object ID within Azure Active Directory (AAD)" / Microsoft Entra ID. See [ChannelAccount Class](https://learn.microsoft.com/en-us/dotnet/api/microsoft.bot.schema.channelaccount?view=botbuilder-dotnet-stable) and [Bot Framework Connector REST API reference](https://learn.microsoft.com/en-us/azure/bot-service/rest-api/bot-framework-rest-connector-api-reference?view=azure-bot-service-4.0).

Microsoft's Teams proactive-messaging guidance describes the stability properties directly ([Send proactive messages - Teams](https://learn.microsoft.com/en-us/microsoftteams/platform/bots/how-to/conversations/send-proactive-messages), "Get the Microsoft Entra user ID, user ID, team ID, or channel ID" and "Get the conversation ID"):

- `aadObjectId` is unique to the user.
- `userId` (from `from.id`) is unique to your agent ID and a particular user; it can't be reused between agents.
- `channelId` is global.
- `conversationId` is unique for each agent within a specific channel; it identifies the conversation, not the user. It is shared in group chats and channels, so it is not a valid per-user key.

Taken together: `from.aadObjectId` is the stable cross-bot Entra identifier; `from.id` is a stable per-user-per-bot identifier; `conversation.id` is not a user key. For account linking inside the school tenant, `from.aadObjectId` is the best primary key (with tenant scope if the bot can ever serve multiple tenants); `from.id` is the usable fallback if the gateway exposes only that. This matches the facts already noted on map #20.

## What the gateway forwards is unknown

`AGENTS.md` says the lecturer provides GatewayBot and points its messaging endpoint at our URL, but the repo does not say whether GatewayBot:

- calls `POST /api/chat` with `{ sessionId, message }` only, or
- posts the raw Teams `Activity` JSON (which would already fail model binding to `ChatRequestDto`), or
- has any fields available to forward, and how it computes `SessionId`.

The repo cannot answer this. Microsoft docs describe what Teams sends to the bot registration; they say nothing about an intermediate gateway's forwarding format. Only the lecturer's GatewayBot implementation or a captured request can answer it.

## How to verify

1. **Ask the lecturer** for GatewayBot's request contract (source, OpenAPI/schema, or a sample HTTP request it makes to `POST /api/chat`), and specifically whether GatewayBot can forward `from.id` and/or `from.aadObjectId` from the Teams activity. Also ask how `SessionId` is derived.
2. **Capture a real request** against a development instance of `TicketServiceBot.API`: log the raw request body/headers (redact secrets) or add a temporary logging middleware. Send a Teams message as user A, then user B in a personal chat, then both users in a group chat where the bot is mentioned. Compare the `SessionId` values:
   - if `SessionId` changes per user and is stable for the same user, it might be `from.id` or a hash of it;
   - if `SessionId` stays the same for both users in the same group chat, or matches `conversation.id`, it is a conversation key, not a sender key.
3. Check whether GatewayBot supports an activity-passthrough mode or custom fields in its forwarding config.

## Smallest contract change

The smallest change depends on what the lecturer can change in GatewayBot:

- **If GatewayBot can forward activity fields (smallest change to our code):** extend `ChatRequestDto` with the sender fields, e.g. required `SenderId` (mapped from `from.id`) and `SenderAadObjectId` (mapped from `from.aadObjectId`), optionally `TenantId` (from `conversation.tenantId` or `channelData.tenant.id`) if multi-tenant isolation matters. Keep `SessionId` for conversation/agent session continuity and `Message` for text. Thread the sender fields from `ChatController.Post` into `AgentChatService` (or the agent's conversation/context) so account-bound tools can key accounts by `SenderAadObjectId` (fallback `SenderId`). GatewayBot must be updated to populate those fields from the incoming Teams activity.
- **If GatewayBot forwards the raw Teams `Activity`:** add a Teams activity endpoint (accepting the activity JSON, reading `activity.From.Id`, `activity.From.AadObjectId`, `activity.Conversation.Id`, `activity.Text`, and replying through the Bot Framework/Teams client), or adapt `ChatController` to accept an activity-shaped payload. This is larger than extending the existing custom JSON contract and is only needed if GatewayBot already sends raw activities or cannot be modified.
- **Security boundary (required before trusting identity):** `POST /api/chat` has no authentication today, and `SessionId` is caller-supplied. Once the body carries a sender identity, any caller who can reach the endpoint could spoof another user's `SenderAadObjectId` and act on their account. The gateway-to-bot call must be authenticated (shared secret/HMAC header, mTLS, or network isolation) or, if we host the Teams activity endpoint directly, requests must be validated with the Bot Framework/Teams authentication flow. Do not use the sender fields for account binding until this trust boundary is closed.
- **Do not use `conversation.id` as the account key.** In personal chats it correlates with a conversation, but in group chats/channels it is shared across users, and Microsoft documents it as the conversation identifier, not a user identifier.

## Open items for the map/follow-up

- The map's assumption that sender identity is available is unverified until GatewayBot's forwarding contract is confirmed by the lecturer or a captured request.
- If GatewayBot forwards only `sessionId` + `message`, and the lecturer cannot expose `from.id` / `from.aadObjectId`, the `$login` / `$loguit` fallback in map #20's "Not yet specified" applies.
- If GatewayBot can forward `from.aadObjectId`, account linking can use that as the stable per-user key.

AI: DeepSeek V4.1 Flash 1214
