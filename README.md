<div align="center">
  <img src=".github/skylab.svg" alt="SKY LAB Logo" width="80" />
  <h1>SKY LAB Forms API</h1>
  <p>
    The dedicated forms backend powering<br/>
    <strong>Yıldız Technical University - SKY LAB</strong>
  </p>
  <p>
    <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=for-the-badge&logo=dotnet" alt=".NET" />
    <img src="https://img.shields.io/badge/PostgreSQL-16-4169E1?style=for-the-badge&logo=postgresql&logoColor=white" alt="PostgreSQL" />
    <img src="https://img.shields.io/badge/Redis-7-DC382D?style=for-the-badge&logo=redis&logoColor=white" alt="Redis" />
    <img src="https://img.shields.io/badge/Docker-Ready-2496ED?style=for-the-badge&logo=docker&logoColor=white" alt="Docker" />
  </p>
</div>

<br/>

> A Forms-only backend organized as a single bounded context with strict Clean Architecture dependency rules.

---

## Tech Stack

| Layer | Technology |
|-------|------------|
| Runtime | .NET 9.0 / C# |
| Database | PostgreSQL (EF Core 9 + Npgsql) |
| Cache & Drafts | Redis |
| API | ASP.NET Core Minimal APIs |
| Service Authentication | Keycloak client credentials |
| Bot Protection | Cloudflare Turnstile |
| Excel Export | ClosedXML |
| Documentation | Swagger / OpenAPI |
| Container | Docker (multi-stage build) |

## Architecture

The repository contains one service and one bounded context: **Forms**. The former Feedbacks module, generic Exports module, and Shared projects have been removed. Capabilities that belong to Forms now live in the appropriate Forms layer.

```text
src/
├── Forms.Domain/                          # Entities, enums, domain models and rules
├── Forms.Application/                     # Use cases, contracts, validators and ports
├── Forms.Infrastructure/                  # EF Core, Redis, outbox, Excel, workers, Integrations/
├── Forms.Api/                             # Minimal API endpoints and composition root
└── Forms.sln
```

### Dependency Direction

```text
Forms.Api ───────────────┐
                        v
Forms.Infrastructure -> Forms.Application -> Forms.Domain
```

### Layer Responsibilities

- **Domain** - Forms entities, enums, domain models, and domain behavior. It has no project or framework dependency.
- **Application** - Use-case services, repository/external-service abstractions, request and response contracts, validators, result types, and orchestration. It depends only on Domain.
- **Infrastructure** - EF Core persistence, PostgreSQL migrations, Redis, Excel generation, and background workers. It implements Application ports. Each external provider has its own folder under `Integrations/` (`SkylabCore`, `SkyMail`, `Cloudflare`, `Oidc`, `RabbitMq`) whose adapters are internal; only its `AddXxx` registration is public.
- **API** - Minimal API endpoints, middleware, Swagger, CORS, and dependency composition: `Program.cs` plugs each provider in with its `AddXxx`.

### Key Patterns

- **Clean Architecture** with inward-only project dependencies
- **DDD-oriented Forms bounded context**
- **Repository and Unit of Work abstractions**
- **Result Pattern** through `ServiceResult<T>`
- **Minimal APIs** with endpoint groups
- **JSONB storage** for flexible form and response schemas
- **Port and Adapter approach** for Redis, identity, mail, and Excel

## Account access gate

Forms reads the permanent denylist of blocked accounts that core writes (core's `docs/account-access-gate.md`). The pipeline and the erasure endpoint ask it through the `IAccountAccessPolicy` port; only the SKY LAB adapter knows core's Redis contract, and with the gate `off` no policy is registered. In `enforce` mode every request carrying a validated token is checked before the endpoint runs; anonymous requests are never checked. The gate opens its own connection to the dedicated access Redis, never to the form cache.

`AccountAccessGate:Mode` (Compose: `ACCOUNT_ACCESS_GATE_MODE`) is `off` or `enforce` and has no default, so a deployment turns the gate off on purpose; Compose sets `off` when the variable is missing. `enforce` requires:

| Setting | Compose variable | Meaning |
|---|---|---|
| `AccountAccessGate:Endpoint` | `ACCOUNT_ACCESS_REDIS_ENDPOINT` | One `host:port`, not a Redis connection string |
| `AccountAccessGate:Username` | `ACCOUNT_ACCESS_REDIS_USERNAME` | Read-only gate ACL user |
| `AccountAccessGate:Password` | `ACCOUNT_ACCESS_REDIS_PASSWORD` | Read-only gate ACL password |
| `AccountAccessGate:Database` | `ACCOUNT_ACCESS_REDIS_DATABASE` | Dedicated gate database, identical across services |
| `AccountAccessGate:Tls` | `ACCOUNT_ACCESS_REDIS_TLS` | Explicit `true` in production; `false` is for local integration tests |
| `AccountAccessGate:CaCertificateFile` | `ACCOUNT_ACCESS_REDIS_CA_CERT_FILE` | Absolute path to the mounted private CA certificate |
| `AccountAccessGate:ClientCertificateFile` | `ACCOUNT_ACCESS_REDIS_TLS_CERT_FILE` | Absolute path to the mounted Forms client certificate |
| `AccountAccessGate:ClientKeyFile` | `ACCOUNT_ACCESS_REDIS_TLS_KEY_FILE` | Absolute path to the mounted Forms client private key |
| `AccountAccessGate:OperationTimeoutMilliseconds` | `ACCOUNT_ACCESS_REDIS_OPERATION_TIMEOUT_MS` | Bounded operation deadline, default `200` (range 50–2000) |
| `AccountAccessGate:RetryAfterSeconds` | `ACCOUNT_ACCESS_GATE_RETRY_AFTER_SECONDS` | Bounded unavailable retry hint, default `1` (range 1–30) |

The mTLS files are required when TLS is on; mount them read-only and never put key contents in an environment variable.

A marker is looked up as `sha256(iss + NUL + sub)` with the `iss` of the validated token itself, so moving `Authentication:Issuer` to a new realm keeps the gate working. A blocked subject gets `401`. A missing contract, malformed marker, timeout, or Redis failure gets `503` with `Retry-After`, without reaching the endpoint. `GET /health/live` never touches Redis; `GET /health/ready` reports `503` until the gate contract reads back.

## Account erasure

Core sends its account erasure command to `PUT /internal/v1/account-erasures/{request_id}` (core's [`docs/account-erasure-command.md`](https://github.com/skylab-kulubu/core-backend/blob/main/docs/account-erasure-command.md), Forms in §10). The route is for core on the internal Docker network: a request that came through Traefik (`X-Forwarded-*`, `Forwarded`, `X-Real-Ip`) gets `404` before the token is read, and the token must carry `azp` `core-erasure` and the `skyforms:account:erase` role in `resource_access.forms.roles`. It is not in Swagger.

- The person must be blocked in the account access Redis, otherwise `409 subject_not_blocked`. An unreadable gate gets `503` (`Retry-After: 30`); a gate set to `off` gets `503` (`Retry-After: 300`).
- The work commits in one transaction and runs on a server-side 90-second budget, not on the request. It is idempotent, so there is no receipt or lock: a repeat answers `200` with zero counts.
- Logs carry the request id, a fixed code and the counts, never the subject or an address.

What changes, deleted forms and archived templates included:

- The person's own responses move to `Silinmiş kullanıcı` (`00000000-0000-4000-8000-000000000000`) with their answers and review note emptied; the response, its status and dates stay. The team's note on an application of theirs that was voided is emptied too.
- Reviewer, archiver, voider and owner columns move to `Silinmiş kullanıcı`, and each form keeps its single owner row. Other collaborator rows, timed attempts, drafts, answer file links and comment read markers are deleted; active workflow runs are terminated.
- The addresses core verified for the person are removed wherever they appear: an answer or note that contains one is emptied, a guest response's `GuestEmail` becomes `NULL` and a pending response event in the outbox loses it. A guest response is not tied to the account, since guest addresses are not verified, so nothing else in it changes.
- Pending response events of the person's own responses are deleted from the outbox, those for RabbitMQ included, and neither the core adapter nor `forms.events` reports a response owned by `Silinmiş kullanıcı` again.
- Names are not searched. Response share links expire within an hour and are left to expire.

## Response reads for core

Core reads a form and its responses from three `GET` routes under `/internal/v1`, to write event tickets from the questions an organizer maps (name, surname, email). They follow the account erasure rules: a request that came through Traefik gets `404` before the token is read, the token must carry `azp` `core` and the `skyforms:responses:read-service` role in `resource_access.forms.roles` (otherwise `403 read_forbidden`), answers are `no-store`, and the routes are not in Swagger.

- `GET /internal/v1/forms/{formId}` answers the title, every question with its `id`, `type`, `question`, `inputType` and `identity`, and the form's team as `collaborators` (`userId` and `role`: `owner`, `editor` or `viewer`; no names or addresses, `Silinmiş kullanıcı` left out), so core lets only the form's team map its questions to an event. A deleted form gets `404 form_not_found`.
- `GET /internal/v1/forms/{formId}/responses?status=accepted&changedSince=&after=&limit=&fields=` answers `{items, nextCursor, watermark}`. Items are in the order of their last change (`ReviewedAt`, or `SubmittedAt` when never reviewed, or the time a team member accepted a provisional response, whichever is later) and id; `after` is the previous page's opaque `nextCursor`; `limit` is 1–200, default 100; `changedSince` is an RFC 3339 time. `watermark` is set on the last page only: two minutes before the read started, so a submission whose transaction ended late is not missed; the next `changedSince` asks from it and may see a response again. A malformed query gets `400 invalid_query`.
- `GET /internal/v1/forms/{formId}/responses/{responseId}?fields=` answers one response, with the guest's name and email when a named guest sent it. A response of another form gets `404 response_not_found`.
- An item carries `formId`, `responseId`, `status` (`accepted`, `pending` or `declined`, as in the core report), `userId`, `hasGuest`, `submittedAt`, `version` (its last change) and `answers`. `answers` holds only the questions named in `fields` (comma separated, at most 20 ids), so an answer core does not map never leaves Forms; without `fields` it is `null`.
- Archived and provisional responses and responses owned by `Silinmiş kullanıcı` are never read.

## Forms Capabilities

Dynamic form creation and response management service.

**Core Features:**

- Form CRUD operations and soft deletion
- JSONB-based flexible form schema support
- Response collection and management
- Multi-step form workflows with conditional branching, see [Form Workflows](#form-workflows)
- Collaborator management with Owner, Editor, and Viewer roles
- Manual review workflow (`Pending -> Approved / Declined`); a workflow step can also be sent back for changes, see [Changes requested](#changes-requested)
- Response archiving
- Form metrics and answer analytics, see [Metrics and analytics](#metrics-and-analytics)
- Reusable component groups
- Anonymous response support; a form whose fields carry `props.identity` (`firstName`, `lastName`, `email`) makes a guest give a name and email, stored with the response; `email` alone marks the question whose answer gets the guest's response mails
- Guest file uploads and Cloudflare Turnstile verification for signed-out respondents, see [Guest uploads and Turnstile](#guest-uploads-and-turnstile)
- Single or multiple response control
- Brand themes: a form's `brand` names the theme its public pages open in, a key of lowercase letters, digits and dashes (at most 32), or `null` for the platform's own look. The frontend owns the themes and keeps its own look for a key it does not know, so a new theme ships without a backend change
- Timed forms: one attempt per person with a deadline the team can extend. An answer is accepted until two minutes after the deadline, so the page's own submission at the deadline arrives in time; opening the form, saving a draft, sending the answer and the expiry worker all apply that one rule, and only after it does the attempt close
- Redis-backed response drafts and component-group editing drafts, and one shared working copy per form that editors change together in real time, see [Form studio](#form-studio)
- Response and component-group sharing tokens
- XLSX response export
- Mail notifications and pending-response reminders: each mail is written to the outbox and sent through SkyMail. One SkyMail cannot take now is retried with backoff for a day, each try waiting at most ten seconds; one it refuses for good (`400`, `413` or `422`, such as an unknown template) is dropped. A reminder marks its responses only after every reminder mail is queued, so a failed scan reminds again rather than never
- Response events: each new response and each status change is written to the outbox as a `response.status-changed` event, in Forms' own words, in the same transaction. The SKY LAB core adapter translates it into core's words and posts it to core (`POST /v1/forms/{formId}/responses`), which writes the tickets of Event forms; Forms itself knows nothing about Events. An undelivered event is retried with backoff for seven days. With core off no adapter takes it; it waits the same seven days, so a setting missing from one deployment loses nothing once it is fixed
- Events on RabbitMQ: the same changes, and a form's status or `closesAt` changing, are written to the outbox in the change's transaction as CloudEvents 1.0 (structured JSON, `source` `/forms`, `dataschema` `urn:skylab:schema:<type>:1`, `traceparent` when the request has a W3C trace) and published to the `forms.events` topic exchange with the type as routing key, persistent, on a channel with publisher confirms; the row is deleted only on the broker's ack and otherwise retried with backoff for seven days. `forms.response.created` (a new response, or a provisional one the team accepts) carries `formId`, `responseId`, `status`, `userId`, `hasGuest`, `submittedAt`, `hiddenFields` and `version`; `forms.response.status_changed` carries `formId`, `responseId`, `status`, `userId` and `version`; `forms.form.updated` carries `formId`, `status` (`open`, `closed` or `deleted`), `closesAt` and `version`. Statuses are the core adapter's words, `version` of a response is its last change as core's response reads give it (`ReviewedAt`, otherwise `SubmittedAt`, or a later acceptance of a provisional response) and of a form its `UpdatedAt`. No name, email, answer or note goes into an event: a guest shows only as `hasGuest`, and the reader takes the rest from the internal reads. The event `id` is the outbox row's id and stays the same on retry. Forms declares nothing on the broker; ops sets up the exchange and its queues. With RabbitMQ off the events wait in the outbox like the core adapter's

**Database Models:**

| Table | Description |
|-------|-------------|
| `Forms` | Form definitions, JSONB schema, status, response settings, the brand key, and the published version |
| `FormWorkingCopies` | One shared working copy per form: the JSONB document editors change, its version and who changed it last |
| `FormEdits` | Each applied studio edit with its version, batch id, editor and operations, kept seven days so clients can catch up |
| `FormComments` | Editors' comments on a question: thread roots and their replies, with who resolved a thread |
| `FormCommentReads` | How far each person has read each comment thread: the creation time of the newest comment they have seen |
| `Responses` | User responses, the name and email a guest typed into the identity fields (only the email when `email` is marked alone), review information, the questions flagged when changes were requested, archive state, and timing |
| `Collaborators` | Collaborator roles with a composite user/form key |
| `ComponentGroup` | Reusable form component templates |
| `Workflows` | Workflow header: name, owner, repeat-run setting, and intake |
| `WorkflowVersions` | One frozen graph per version, in draft, published, or archived state |
| `WorkflowNodes` | The forms a version chains, which one starts the flow, and whether each step needs review |
| `WorkflowTransitions` | Routes between nodes, with trigger, JSONB condition, and priority |
| `WorkflowInstances` | One user's run of a workflow, bound to the version it started on, and who voided it with which note |
| `WorkflowSteps` | Each position in a run, with its response, the route chosen out of it, and which submission of the step it is |
| `OutboxMessages` | Messages delivered after the change that caused them by one dispatcher: response events for core and for RabbitMQ, written in the change's own transaction, and mails; a row is deleted once delivered |

## Form studio

Editors change a form together in the studio. A form has two states: the **published form** (`Forms`), which respondents fill in, and one shared **working copy** (`FormWorkingCopies`), which every editor of the form changes. Saving copies the working copy onto the published form; until then respondents keep seeing the published one.

```text
editor ── Edit ──> working copy (version 41 -> 42) ── publish ──> Forms (published version 3 -> 4)
                          |
                          └── Edits v42 ──> the other editors in the studio
```

### Edits

An edit is a batch of operations on the working copy's JSON document. The document holds `title`, `description`, `schema`, `status`, `allowAnonymousResponses`, `allowMultipleResponses`, `requiresManualReview`, `task`, `closesAt`, `timeLimitMinutes` and `brand`. The editing team is not part of it, see [Editing team](#editing-team).

| Operation | Shape | When its target is gone |
|---|---|---|
| `set` | `{ op, path, value }`. `path` is a setting (`["title"]`), a question part (`["schema", id, "type" or "props" or "condition"]`) or one prop (`["schema", id, "props", key]`); `null` removes a prop or a condition | skipped |
| `insert` | `{ op, field, after }`; `after: null` puts the question first | an unknown `after` puts it last; an id already in the form skips it |
| `remove` | `{ op, id }` | skipped |
| `move` | `{ op, id, after }` | skipped |
| `replace` | `{ op, document }` | applied |
| `reset` | `{ op }`, which the server turns into a `replace` with the published document | applied |

The server applies a batch to the latest working copy, raises the version by one, stores the applied operations in `FormEdits` and answers with them. Operations whose target is gone are **skipped, not rejected**: the answer counts them in `skipped`, and a batch where nothing applied keeps the version and answers `version: null`. A batch is rejected as a whole (`400`) only when it breaks a rule: an unknown path or value shape, a title over 100 characters, more than 200 operations, a document over 512 KB, or removing or retyping a question that a published workflow routes on.

Every batch carries a client-made `batchId`. Sending the same batch twice applies it once and answers the stored result, so a client can resend after a dropped connection. Writes are ordered by the working copy's `xmin`; a write that loses the race starts over, up to five times, before answering `409`.

> **Keep both engines in step:** the frontend applies the same operations locally (`src/lib/studio/doc-ops.js`) to show its own edits before the server answers. If the two apply an operation differently, a client's copy drifts from the server's, so change both together.

### Real-time hub

The studio connects to the SignalR hub at `/hubs/studio`. Hub methods answer in the usual `{ status, data, message }` envelope.

| Direction | Name | Purpose |
|---|---|---|
| client to server | `Join(formId, version)` | Join the form's group. Answers the edits after `version`, or `snapshotRequired: true` when they are no longer stored, plus `canEdit` and the people in the studio. Owners, editors and service administrators may join; a viewer gets `403` |
| client to server | `Edit(formId, { batchId, ops })` | Apply a batch, see [Edits](#edits). Needs an owner or editor |
| client to server | `Presence(formId, { selection, editing, here })` | Share the selected question ids, the question being typed in, and whether this form is the one on screen (`here: false` for a form kept open in the background, as the workflow studio does for every step); nothing is stored |
| client to server | `Cursor(formId, { anchor, x, y })` | Share the pointer as a position inside a question (`anchor` is its id) or the card (`card`); `anchor: null` hides it. Relayed to the others in the group, never stored |
| client to server | `Leave(formId)` | Leave the group |
| server to client | `Edits(formId, edit)` | Another editor's applied batch |
| server to client | `Published(formId, published)` | The form was saved; carries the published document and whether the working copy still differs from it |
| server to client | `Team(formId, team)` | The editing team changed; a member who lost access is also removed from the group |
| server to client | `Presence(formId, members)` | Who is in the studio, whether the form is on their screen, and what each person selected |
| server to client | `Cursor(formId, cursor)` | Another person's pointer, with their connection `key` and user id |
| server to client | `Comments(formId, thread)` | A comment thread changed; a thread with no `comments` was deleted |

A client that misses an edit (a gap in versions, or a reconnect) calls `Join` again with the last version it has. Edits, presence and pointers go only through the hub; loading a form, publishing and the editing team stay on HTTP.

The account gate runs on every hub call. For `Cursor`, which a client sends up to 20 times a second, an allowed decision is reused for 5 seconds on the same connection, so pointers do not turn into a Redis read each; every other call is checked each time.

> **One instance:** the people in each studio are kept in the API process's memory, and edits reach only the connections of that process. A second API instance needs a SignalR backplane and a shared member list before it starts.

### Publishing

`POST /api/admin/forms/{id}/studio/publish` with `{ workingVersion }` saves the working copy onto the published form. When `workingVersion` is not the working copy's current version the answer is `409`: someone edited after the client last synced, and nobody publishes a state they have not seen. Publishing runs the checks of `PUT /api/admin/forms/{id}`, raises `publishedVersion` and tells the group through `Published`. A blank title is published as `Adsız form`, an anonymous form allows multiple answers and drops its time limit, and a task without text is removed; the working copy keeps what the editors typed. The working copy remains after publishing, and its `dirty` flag says whether it differs from the published form.

`PUT /api/admin/forms/{id}` still replaces the whole form. It answers `409` while the working copy holds unpublished changes, so it cannot overwrite them, and on success it moves the working copy to the new form with a `replace` edit.

### New forms

`POST /api/admin/forms/studio` with `{ document }` creates a form when its editor first changes something. The published form starts closed with an empty schema and `publishedVersion: 0`, so respondents cannot open it before the first save; until then its title in lists follows the working copy. The form list reports `publishedVersion` so a client can mark such forms.

### Editing team

`PUT /api/admin/forms/{id}/collaborators` with `{ collaborators: [{ userId, role }] }` saves the team at once, outside the working copy, and tells the group through `Team`. The usual team rules apply: the owner stays, and an editor may only add or remove viewers.

### Comments

Editors discuss a question in **threads** attached to its id. Comments are not part of the working copy, so saving, undoing or discarding a draft does not touch them, and respondents never see them. Removing a question leaves its threads in place: the client hides them, and they come back if the removal is undone.

Reading needs access to the editor; writing needs the right to edit the form. Everyone edits and deletes their own comments, and the form's owner may delete any. Deleting the first comment deletes the thread. A resolved thread takes no replies until it is reopened. A comment holds at most 2000 characters.

Every change goes through HTTP and reaches the group through `Comments`, the sender included, so clients merge a thread by its id. A client that was disconnected reads the list again.

Each person has a **read marker** per thread: the creation time of the newest comment they have seen. `POST …/comments/{threadId}/read` with `{ commentId }` moves it to that comment and **never back**, so a late request from an older tab cannot undo a newer one. `GET …/comments/reads` returns the caller's markers as `{ threadId, readUntil }`; the client counts an open thread as unread when its newest comment is someone else's and newer than the marker, or when there is no marker. Markers stay out of the thread contract because `Comments` goes to the whole group. Both calls need access to the editor, like reading. The migration that added markers marked every existing thread read for the form's team at that moment, so old comments did not all appear as new; someone added to the team later sees the open threads as unread.

### Retention and old drafts

`FormEdits` rows older than seven days are deleted every hour; a client that comes back later gets `snapshotRequired` and reloads the working copy. The per-person editor drafts in Redis (`/api/admin/forms/{id}/draft`) are only read now: `GET /api/admin/forms/{id}/studio` returns the caller's draft as `legacyDraft`, and the studio applies it to a form that has no working copy yet, then deletes it.

## Metrics and analytics

Every count below leaves out **archived answers**, along with provisional answers and answers sent back for changes. The overview, the analytics, the channels, both form lists and the service dashboard therefore agree with the response list.

`GET /api/admin/forms/{id}/metrics` reads one row per answer and adds up the rest in memory, so a single query serves every figure:

- **Trends.** `dailyTrendPercentage` compares the last seven days with the seven before, `hourlyTrendPercentage` the last 24 hours with the 24 before. Equal windows keep a half-finished day from reading as a drop. `GET /api/admin/forms/metrics` compares its weekly figures the same way.
- **Filling time.** `medianCompletionTime` is the median in seconds, next to `averageCompletionTime`. The clock runs while the page is open, so one tab left open for a day moves the average and not the median.
- **Waiting answers.** `pendingCount` includes the unverified answers and `flaggedCount` says how many those are.
- **Review.** `review` is `null` until an answer waits or has been decided. It carries `decidedCount`, `medianDecisionSeconds` from submission to decision, `oldestPending` (`responseId`, `submittedAt`) and `reviewers` (`userId`, `decisions`), most decisions first. Reviewers come as ids on purpose: names live in core, and the overview must not wait for it, so the client reads them from the form's team. `oldestPending` looks only at `Pending` answers, the ones the list's pending filter shows, and a decision no reviewer made is left out.
- **Channels.** Each row of `channels` adds `approved`, `declined` and `campaigns`, whose rows carry `campaign`, `responses`, `approved` and `declined`, with the row without a campaign last. The untagged channel has no `campaigns`. Core keeps clicks per source only, so campaigns have none.
- **Form life.** `lifetime` is `null` for a form without answers. `days` lists every Istanbul day from the first answer to today with its `count`. `closesAt` is the form's closing time, or the intake's for the start form of a published workflow.

`GET /api/admin/forms/{id}/analytics` takes four optional filters that narrow the answers before anything is counted:

| Parameter | Effect |
|-----------|--------|
| `Status` | Only answers in this status, as a number. `1` is `Pending` alone, like the list's filter; unverified answers stay out |
| `SinceDays` | Only answers from the last so many days. A value below 1 is ignored |
| `AnswerQuestionId`, `AnswerValue` | Only those who gave this answer, see the rule below |

An answer filter matches **exactly what the option's row counted**: the whole trimmed answer, or one selection of a multiple-choice question, case-sensitively. A looser match would merge rows the distribution keeps apart, and the list would stop agreeing with the number the reviewer clicked. A blank `AnswerValue` matches nothing. Only the unfiltered result is cached: the cache key is per form and a submission deletes it, so a filtered result could outlive the answers behind it.

Each question reports `askedCount`, `answeredCount` and `skippedCount`, which is asked minus answered: someone who never saw a conditional question did not skip it. Every answer stores every question of the form, blank when hidden, so `askedCount` cannot be read from the stored rows alone. It runs the question's `condition` against each answer with the same rules as the form page (`FormQuestionVisibility`, which must change together with the client's `checkCondition`), which also holds for answers stored before this count existed. A question added after an answer is left out of that answer, and a hidden question that holds an answer anyway counts as asked. A `short_text` with `props.inputType` `number` is analyzed as `Number`. Rows of choice, multiple-choice, toggle and number questions carry `approvedCount` and `declinedCount`, and the result carries `decisions` (`approved`, `declined`) for the answers it counted.

`GET /api/admin/forms/{id}/analytics/questions/{questionId}/answers` pages the non-blank answers to a question, newest first, 8 per page by default, as `{ responseId, user, guest, submittedAt, status, answer }`. It takes the same four filters, so the list agrees with the counts beside it. `Search` looks in the answer, in what the person gave to the form's name and address questions (a `short_text` with `inputType` `name` or `email`, or a `props.identity` field), and in a guest's stored name and address. Those answers are in Forms for everyone, signed in or not: the form page fills a signed-in person's name question from their account and stores it with the answer, so **a form that asks for a name never needs core to search**. Core is asked only when a signed-in person's answer holds no name and nothing else matched. It has no bulk lookup, so that costs one request per person; the result is kept for five minutes under the analytics prefix, which account erasure clears. The names get three seconds: past that, or without core, `Search` still finds everything Forms holds, so a slow core cannot hold the list.

## Form Workflows

A workflow chains several forms into one application. The definition is a **directed acyclic graph**: it may branch, but a single application follows **exactly one route** through it and never moves back to an earlier form. The one exception is a reviewer asking for changes, which opens the same form again as the step's next submission (see [Changes requested](#changes-requested)). A route may span at most **three forms**, while the workflow as a whole may hold more.

Routing is decided the moment an answer arrives and is then written to the application. Nothing is recomputed on later reads, so editing a definition can never change the path an application already took.

```text
                      ┌─ answer = A ─> Form 2A ─ approved ─┐
Form 1 ───────────────┤                                     ├─> Form 3
                      └─ otherwise ──> Form 2B ─ approved ──┘
```

### Definition and versions

| Entity | Holds |
|--------|-------|
| `FormWorkflow` | Name, owner, whether one user may run the flow more than once, and whom it lets in |
| `FormWorkflowVersion` | One frozen copy of the graph, in `Draft`, `Published`, or `Archived` |
| `FormWorkflowNode` | One step: the form it shows, its `NodeKey`, whether it starts the flow |
| `FormWorkflowTransition` | One route out of a node: trigger, optional condition, priority, target |

Publishing freezes a version. Editing a published workflow opens a **new draft** instead of mutating what is live, and an application keeps running on the version it started on, even after a newer one is published and even when the newer one no longer contains the form the applicant is on. A saved graph that **matches the live version** (steps, review settings, positions, routes, priorities and conditions) opens no draft and removes an open one, so a workflow reports unpublished changes only when publishing would change something.

Steps are addressed by **`NodeKey`**, not by id. Node ids are regenerated for every version, so conditions that point at an earlier step survive a new draft.

### Triggers and routes

| Trigger | Fires when |
|---------|------------|
| `ResponseSubmitted` (0) | The answer is saved and the form needs no review |
| `ResponseApproved` (1) | A reviewer approves the answer |
| `ResponseDeclined` (2) | A reviewer declines the answer |

A node's own review setting decides which triggers are legal: a step that requires review may only route on approval or decline, and a step that does not may only route on submission. Allowing both would pick a route twice for the same step and leave the application on two branches at once. Asking for changes is a review outcome but not a trigger: it picks no route.

Within one trigger, transitions are evaluated by ascending `Priority` and the first matching condition wins. **A transition with no condition is the default route** and is always evaluated last, whatever its priority. A trigger with no transitions at all ends the flow, so a terminal step needs no configuration.

> **A conditional group needs a default route.** Publishing fails without one, because an answer that matches nothing would otherwise leave the application with nowhere to go.

### Conditions

A condition reads the answer snapshot, never the live form. Rules address a question by id, optionally in an earlier step through `nodeKey`:

```json
{
  "operator": 0,
  "rules": [
    { "questionId": "department", "comparison": 0, "value": "engineering" },
    { "nodeKey": "stage1", "questionId": "experience", "comparison": 6, "value": "2" }
  ]
}
```

`operator` is `0` for **all** and `1` for **any**.

| Value | Comparison | Reads |
|-------|------------|-------|
| 0, 1 | `Equals`, `NotEquals` | The whole answer, trimmed and case-insensitive |
| 2, 3 | `In`, `NotIn` | `values`, against the whole answer and against the answer split into its selections |
| 4 | `Contains` | `value` as a substring of the answer |
| 5-8 | `GreaterThan`, `GreaterThanOrEqual`, `LessThan`, `LessThanOrEqual` | Both sides parsed as numbers |
| 9, 10 | `IsEmpty`, `IsNotEmpty` | Only whether an answer exists |

A multiple-choice answer is split from a JSON array (`["react","vue"]`) when it looks like one, and from a comma-separated list otherwise. Because answers are stored as the option's visible text, a condition compares labels, not option ids: a label a condition reads cannot be renamed without breaking the route, which is why the form contract reports those labels as locked.

Answers are stored as text, so numeric comparisons parse both sides with a decimal point. A single comma with no dot is read as a decimal separator, so `3,5` is 3.5, while anything ambiguous such as `1.234,5` fails to parse. **A rule that cannot read its answer evaluates to false instead of throwing**, so one malformed answer can never break routing for everyone else.

> **Enums travel as numbers but are stored as names.** Requests and responses use the numeric value, matching the rest of this API. The `Condition` column is jsonb and keeps the names (`"comparison": "greaterThanOrEqual"`) so a stored definition stays readable.

### Applications

| Entity | Holds |
|--------|-------|
| `FormWorkflowInstance` | One user's run: the version it is bound to, its status and outcome |
| `FormWorkflowStep` | One position in that run: node, response, previous step, chosen transition, sequence, round |

A step with no `CompletedAt` is the step the application is waiting on. When that step already carries a response, the application is **waiting for review**. There is no separate status for that, so the two can never disagree.

Opening the workflow's **start form** resumes an application at whatever step it reached. Opening another node's form directly is refused, so a shared link cannot skip a step or enter a branch that was never chosen.

### Changes requested

A reviewer may send a step under review back to the applicant instead of approving or declining it: `PATCH /api/admin/forms/responses/{id}/status` with `newStatus: 6` (`Returned`), a `note` that goes to the applicant and is required, and optional `questionIds` to flag.

- The step closes without a route, and a new step opens on the **same node with the same sequence** and the next `round`. The applicant does not see a new step: the journey keeps one row per stage, and that row carries `revision` (`round`, `note`, `returnedAt`, `questionIds`).
- The form opens filled with the returned answers: the display payload's `revision` adds them as `answers`.
- The returned response stays in the application, and the reviewer sees every submission of the step as its own round. It is left out of the response list unless the list is filtered by status `6`, and out of analytics, exports and conditions; core gets it as `declined`. It cannot be archived or reviewed again.
- The applicant gets the status mail with `status: returned`, the same form as `nextFormId` and, when questions were flagged, `questionCount`.
- It is not offered on a timed step, because a timed form has one attempt per person, nor on a form past its closing time. The response detail's `workflow.canReturn` tells the client whether it is offered.

### Voided applications

`POST /api/admin/workflows/runs/{instanceId}/void`, with an optional `{ "note": "..." }` for the person, voids an application. A finished one in a workflow people may run once gets a new right to apply; a running one starts over. The workflow owner, or an Owner or Editor of a form in the application, may do it.

- The open step closes and every response of the application is archived. The application stays in the history as `Voided` (4) with `voidedAt`, `voidedBy` and `voidNote`.
- A voided application does not count as the one run a workflow allows, and its owner may start again while the workflow is closed to new applications (`NewRunsClosed`), though not when it is `Closed`.
- The start form reports it in `lastRun` with `state: 8`, the team's note as `reviewNote`, and the voided application's journey, where a step left unanswered has the status `stopped`.
- The person gets the status mail with `status: reopened`, the workflow name as `formTitle` and the start form as `nextFormId`.
- It is refused for an application already voided, in an archived workflow, in a workflow with a timed step (the old attempt would hold the new one), and for a finished application where people may already apply again. The response detail's `workflow.run` reports `canVoid` and, when voiding is refused, `voidBlock`: `voided`, `workflowArchived`, `timedStep` or `repeatable`.

### Tracking applications

Two read-only endpoints show the team where applications stand. Both answer to the workflow owner and to service administrators.

`GET /api/admin/workflows/{id}/runs/overview` counts applications. `steps` follows the current version (the published one, else the draft) in **flow order**: by `depth`, the longest route from the start, then in the order the routes reach each step. Every step counts the running applications waiting on it (`count`) and splits them into `awaitingReview`, `awaitingApplicant`, `timerRunning` and `revisionRequested`. A step that only an older version has but that still holds running applications comes last with `isRemoved: true`, so the counts always add up to `activeRunCount`. `finished` counts ended applications by result: `completed`, `declined`, `timedOut`, `voided` and `stopped`. Each step carries its own `finished` with the applications that ended on it, split the same way, so it matches the finished list filtered to that step. `routes` counts the routes applications took, one row per `sourceNodeKey`, `trigger` and `targetNodeKey`, which is `null` for a route that ended the workflow. Routes are matched across versions by step key, and only a step that closed on a route adds to them: a trigger with no routes, a request for changes, an archive or a void closes a step without one. Each row of the workflow list carries the same overview as `runs`.

Each step of this endpoint also carries `timing` (`medianSeconds`, `passed`), `null` until someone has gone past it. It covers applications that moved on to a next step or finished the workflow, measured from when the step first opened to when they left it, so rounds of changes count as time at the step. Applications still at the step, declined there or voided are left out: `timing` answers how long getting through takes. The workflow list's `runs` has no `timing`, because it would scan every step of every listed workflow.

`GET /api/admin/workflows/{id}/runs` lists applications, 20 per page by default and at most 100. `Filter` is `0` for running applications (the default), `1` for those waiting for review and `2` for finished ones; `NodeKey` keeps the applications at that step, which for a finished application is the step it ended on. Running applications come oldest step first, so whoever has waited longest leads; finished ones come most recent first. `State` keeps the applications in one state of the table below, the same `state` their rows carry, so a client can list who waits for review at a step without paging through the rest. A row carries the applicant, `state`, the step (`nodeKey`, `formId`, `formTitle`, `sequence`, `round`), `startedAt`, `stepStartedAt`, `deadlineAt` while a timer runs, `completedAt`, and `latestResponse` (`id`, `formId`), the newest answer of the application.

| `state` | Meaning |
|---------|---------|
| `0` | Waiting for the applicant to fill in the step's form |
| `1` | The applicant started a timed form; `deadlineAt` is set |
| `2` | A reviewer asked for changes, see [Changes requested](#changes-requested) |
| `3` | Answered and waiting for review |
| `4` | Completed on an approval or submission route that ends the workflow |
| `5` | Declined on a route that ends the workflow |
| `6` | Ended because a timed step ran out |
| `7` | Voided by the team, see [Voided applications](#voided-applications) |
| `8` | Stopped without a result, for example by a faulted route or an erased account |

Like the review state in [Applications](#applications), these states are read from what the application already stores (the open step, its response, its round and a running attempt), so they cannot disagree with the steps. The list has **no applicant search**: names and addresses live in core, which has no bulk lookup, so a search would cost one request per applicant.

### Application journey

The public payloads describe the whole application so the client can show where the applicant stands. `GET /api/forms/{id}` and `POST /api/forms/responses` carry a `workflow` block in `data` whenever the form belongs to a published workflow:

```json
"workflow": {
  "title": "Ekip Başvurusu 2026",
  "maxSteps": 3,
  "route": [
    { "stage": 1, "formTitle": "Ön Başvuru", "status": "submitted", "requiresManualReview": false, "certain": true, "submittedAt": "2026-09-12T14:32:00Z" },
    { "stage": 2, "formTitle": "Teknik Görüşme Formu", "status": "current", "requiresManualReview": true, "certain": true },
    { "stage": 3, "formTitle": "Üyelik Bilgileri", "status": "upcoming", "requiresManualReview": false, "certain": true }
  ]
}
```

`route` has three parts: the steps the application already took, read from its own steps with `submittedAt`, `reviewedAt` and `reviewNote`; the step it is waiting on; and the steps it is expected to take next. Expected steps follow the approval route of a reviewed step and the submission route of any other, taking the default route where several exist. **None of them is promised**: `certain` turns `false` as soon as a route depends on an answer, and an upcoming step whose form depends on the answer has `formTitle: null`. `maxSteps` is the longest route still possible from the current step across every trigger, so the client can draw the remaining steps without inventing a total.

| `status` | Meaning |
|----------|---------|
| `submitted` | Answered on a step without review |
| `approved` / `declined` | Reviewed; `reviewedAt` and `reviewNote` are set |
| `inReview` | Answered and waiting for review |
| `current` | The form the applicant fills in next |
| `upcoming` | Expected later; see `certain` |
| `stopped` | Left unanswered when the team voided the application |

A finished application has no upcoming steps, and a refused submission carries no `workflow` block.

A workflow that lets people apply again keeps the **last result** in view. When the applicant's previous application ended (completed or declined) and intake is open, the start form's display payload adds `lastRun`, so the client can show how it ended before opening the new form:

```json
"lastRun": {
  "state": 4,
  "reviewNote": "Bu dönem yazılım ekibinde yer kalmadı.",
  "reviewedAt": "2026-09-24T16:20:00Z",
  "workflow": {
    "title": "Ekip Başvurusu 2026",
    "maxSteps": 2,
    "route": [
      { "stage": 1, "formTitle": "Ön Başvuru", "status": "submitted", "requiresManualReview": false, "certain": true, "submittedAt": "2026-09-12T14:32:00Z" },
      { "stage": 2, "formTitle": "Teknik Görüşme Formu", "status": "declined", "requiresManualReview": true, "certain": true, "submittedAt": "2026-09-20T10:05:00Z", "reviewedAt": "2026-09-24T16:20:00Z", "reviewNote": "Bu dönem yazılım ekibinde yer kalmadı." }
    ]
  }
}
```

`state` is `3` for a completed application, `4` for a declined one and `8` for one the team voided (see [Voided applications](#voided-applications)), and `workflow` is that application's own journey. A faulted application adds nothing, so it never stands between the applicant and a new start.

Forms used on their own get the smaller part of the same information. The display payload's `form.requiresManualReview` tells the client whether an answer goes to review, and `form.allowAnonymousResponses` whether the form also takes answers without sign-in, so a respondent whose session ends mid-form can be offered to go on as a guest; answered states (`201`, `600`, `601`, `602`) add `formTitle` and `submittedAt`; `401` and `410` add `formTitle`, so every status screen can name the form. A signed-in user who already answered a form that takes one response gets `201` or the review status, never the form again.

### Intake

`FormWorkflow.Intake` decides who may still move through a workflow. It lives on the workflow rather than on a version, so a change takes effect at once without publishing and also reaches applications bound to older versions.

| Value | New applications | Running applications |
|-------|------------------|----------------------|
| `Open` (0) | Start as usual | Continue |
| `NewRunsClosed` (1) | Refused with `newRunsClosed` | Continue |
| `Closed` (2) | Refused with `workflowClosed` | Stopped with `workflowClosed` at the next form to fill in |

Displaying or submitting a refused form returns `410` with `reason`, `stage`, and `startFormId` in `data`. `stage` is `0` for someone who has not started and the current step's sequence for a stopped application, which is how the client tells the two apart. A refused submission saves nothing.

The start form checks in a fixed order: steps the user may not open yet, then how a finished application ended, then intake, and only then shows the form. A user who may run the workflow once therefore still sees their outcome after it closes; one who may run it again gets the form with `lastRun` while intake is open (see [Application journey](#application-journey)). Someone whose application the team voided gets the form even while new applications are closed (see [Voided applications](#voided-applications)).

Closing writes nothing to the applications and does not stop review, so answers already waiting can still be approved or declined. An applicant whose step is under review keeps seeing it as under review and is stopped only when the next form would open. Reopening the workflow lets every application continue from the step it reached. Archiving closes a workflow for good: its intake can no longer change, and unlike closing it writes to the applications. One waiting for its applicant to fill a form ends without a result (the run overview shows it as stopped) and the published version's step forms close, so an old link to a later step no longer opens as a standalone form; a timed attempt of such an application closes without a provisional response when its time runs out. One waiting for review stays open: the answer can still be approved or declined, the decision is mailed to the applicant, and the application ends with that decision instead of moving on. Changes can no longer be requested in an archived workflow. Archiving changes the version of every running application first, so a decision racing it gets `409` instead of opening a next step.

### What the database enforces

These are constraints rather than checks in code, so a race cannot get past them.

| Constraint | Prevents |
|------------|----------|
| One step per application with `CompletedAt IS NULL` | Two branches running at once |
| `WorkflowSteps.ResponseId` unique | A repeated submission opening a second step |
| One `Active` application per workflow and user | Two concurrent first submissions both starting a run |
| One `Published` and one `Draft` version per workflow | Ambiguity about which definition is live |
| Unique `(version, source node, trigger, priority)` | Two routes tied at the same priority |
| One node per form and one start node per version | An answer that belongs to no single step |
| `xmin` on the application, touched by every write to its steps | Two concurrent submissions of one step both saving an answer, and a lost update when two requests advance the same run |

The request that loses such a race gets `409` with the usual envelope instead of a `500`.

> **Order matters when saving.** Closing a step and opening the next one are two saves inside one transaction, because a single save would let the provider write the insert before the update and trip the one-open-step index. The same applies to archiving a published version before promoting a draft.

### Publishing

`POST /api/admin/workflows/{id}/publish` validates before it promotes anything. A draft that does not validate leaves the live version untouched and returns every finding at once, and a draft may be saved unfinished so the editor can work on it. Saving still refuses what the database would reject: a missing, duplicated or over 64-character step key, one form in two steps, an unknown trigger, and two routes of a trigger tied at one priority.

Publishing refuses a definition that has no start node or more than one, contains a cycle, has a route longer than three forms, leaves a node unreachable, points a route at a node that does not exist, mixes a trigger with the wrong review setting, leaves a conditional group without a default route, ties two routes at one priority, or reads a question the form does not have.

A condition may only read a step that lies on **every** route to the step being left. Reading a step that some routes skip would silently evaluate against an answer that was never given.

The forms themselves must also hold up: each must exist, be open, reject anonymous answers because a run belongs to a signed-in user, and name the workflow owner as an Owner. A form may belong to at most one published workflow, or an answer could not say which run it belongs to.

### Saving from the studio

`POST /api/admin/workflows/{id}/save` saves everything the studio edits in **one transaction**: the name, description and repeat-run setting, the graph, and the working copies of the forms that changed (see [Form studio](#form-studio)). The graph is published when it differs from the live version, so what a save returns is what applicants see. Applications already running stay on the version they started on, as with publishing.

The checks run **before anything is written**, against the forms as the save will publish them rather than as they are live, so a condition may read a question added in the same save. Removing a question the live graph reads still takes two saves, because the studio refuses that edit while the question is locked (see [Edits](#edits)): the first save stops the graph reading it, the second publishes the form without it. A graph that does not validate returns its findings in `validation`, the same codes publishing uses. A form that cannot be saved fails the whole request and is named in `failedFormId`; so does a form whose working copy moved past the version the request names, with `409`. Either way nothing is written. Clearing drafts and caches and the `Published` message to the form's studio group wait for the commit, so a refused save leaves them alone.

The body carries `name`, `description`, `allowMultipleRuns`, `definition` in the shape `PUT /definition` takes, and `forms`, a list of `{ formId, workingVersion }` in which `workingVersion` is the working copy version the studio has seen, as `POST /api/admin/forms/{id}/studio/publish` takes it. A form may appear once, and the caller needs the right to edit each form. The response carries the saved `workflow` and `forms`.

### Forms used by a published workflow

Publishing locks the parts of a form that routing depends on. While the workflow is live you may still add questions, fix wording, and reorder the schema, but you cannot remove a question a condition reads, open the form to anonymous answers, close it, or delete it. A workflow is stopped through its intake, not by closing its forms one by one.

The review setting is not locked because a step carries its own. The form's value applies only when the form is used on its own, and it is the default for a step added without one. Turning review on in a new version leaves running applications alone, since each stays on the version it started on.

One lock the backend cannot enforce: **the option labels a condition compares against**. Answers are stored as the option's visible text and the backend never reads the option list out of a question's `props`, so renaming an option silently stops the condition from matching. The form contract reports those labels so the editor can protect them.

> **Legacy:** `Forms.LinkedFormId` and the `step` and `linkedFormId` fields in the public payloads survive from the older two-form chaining. Nothing reads the column any more, and the payload fields are filled only for two-step workflows so the previous client keeps working. Both go away once the frontend reads `state` and `stage`.

## Signed-in answer files

A signed-in respondent's browser uploads a file answer to core itself, as `answer_file`: private, encrypted, malware-scanned and the respondent's own. Core purges an `answer_file` that no record links within 24 hours, so Forms links each one in core (`POST /v1/media/{id}/attachments`, role `answer`, on the respondent's behalf) for as long as something in Forms holds it:

- **Draft.** Saving a response draft links its file answers to the draft (`owner.type` `draft`, `owner.id` `<formId>:<userId>`). Taking the file out of the draft, deleting the draft, submitting, or a form change that clears drafts removes that link. A draft that expires in Redis says nothing, so a daily check finds it.
- **Response.** Saving a signed-in response links its file answers to the response, written in the same transaction as the response: on a form of its own, on a workflow step, and in the provisional response a timed form builds from the draft when time runs out. Removing a provisional response (more time given, or a later submission) removes its links.

Forms keeps each link in `AnswerFileLinks` with core's attachment id, which removing the link needs. `AnswerFileLinkWorker` applies them every 10 seconds and retries a failure with a growing delay of up to an hour, so a core outage delays a link but loses none; a file that was linked once stays in core for 30 days after its last link goes. A file core no longer has, one uploaded without a purpose (`legacy`), someone else's, or one the scan rejected is not linked.

On submit Forms refuses a file answer that is not a file id (`fileExpired`), reads each file answer from core and refuses one that is not the respondent's `answer_file` or a legacy file someone else uploaded (`fileExpired`), whose type or size the question does not allow (`fileTypeNotAllowed`, `fileTooLarge`), that is still scanning (`fileScanning`, `409`) or that the scan rejected (`fileRejected`). Signed-in respondents can upload PDF, JPEG, PNG and DOCX of at most 50 MiB, narrowed by the question's `acceptedFiles` and `maxSize`; for an image, which core re-encodes, the size checked is the stored one. A `legacy` file, uploaded before answer files were private, is accepted as before and not linked.

## Guest uploads and Turnstile

Signed-out respondents (guests) can attach files on forms that take answers without sign-in (`allowAnonymousResponses`). A guest's browser never sends the file to core. It sends it to Forms, which checks the guest's upload session, uploads the file to core with its own service account (purpose `answer_file_guest`: private, encrypted and malware-scanned) and links it to the response in core when the answer is saved. Signed-in respondents upload to core themselves; see [Signed-in answer files](#signed-in-answer-files).

Cloudflare Turnstile guards the two guest entry points: opening an upload session (action `guest-upload`) and submitting an answer (action `guest-submit`).

### When it is active

Guest uploads are **active** only when `FORMS_GUEST_UPLOADS=on` **and** `TURNSTILE_SECRET_KEY` is set. With the mode on and no secret, Forms logs a warning at startup and keeps guest uploads off, because a session without verification would let anyone push files into core through the Forms service account. Forms logs the effective state (Turnstile on or off, guest uploads on or off) once at startup.

- `GET /api/forms/guest-uploads` returns `{ "maxBytes": 52428800, "types": ["application/pdf", "image/jpeg", "image/png"] }` while guest uploads are active and `data: null` otherwise. The form editor reads it to decide whether an anonymous form may have file questions.
- `GET /api/forms/{id}` adds the same object as `guestUploads` for a form that takes signed-out answers.
- While guest uploads are active, anonymous forms may have file questions. While they are off, saving such a form is refused as before.

### Flow

1. **Session.** `POST /api/forms/{id}/guest-uploads/sessions` with `{ "turnstileToken": "..." }` returns `{ sessionId, expiresAt }`. A session belongs to one form and lives six hours.
2. **Upload.** `POST /api/forms/{id}/guest-uploads` as `multipart/form-data` with `questionId` and `file`, the session in the `X-Guest-Upload-Session` header. Forms checks the question, the size and type, and the counters, uploads the file to core and answers with the media `id` and `status: "scanning"`.
3. **Scan.** `GET /api/forms/{id}/guest-uploads/{mediaId}` with the same header answers `status` `scanning`, `ready`, `rejected` (with `scanResult`) or `missing` (core no longer has the file).
4. **Submit.** The answer to a file question is the media id. `POST /api/forms/responses` carries `turnstileToken` and, when it has file answers, `guestUploadSession`. Forms accepts a file only when the session holds it for that question and core reports it clean and unattached. It links the files to the new response id in core **before** saving; if the save fails, it removes those links again, and after a successful save the session forgets the files.

### Limits

| Limit | Value |
|-------|-------|
| File size | 50 MiB, or the question's `maxSize` when that is smaller |
| File types | PDF, JPEG and PNG, narrowed by the question's `acceptedFiles`. Core checks the content again |
| Request body | 52 MiB, larger bodies get `413` |
| Files per session | 10 |
| Sessions per client address and minute | 30 |
| Files per client address and minute | 60, also counted before the request body is read, per instance, so a flood is refused without reading its files |
| Guest files per form and minute | 200 |

The counters run on clock minutes, so `retryAfterSeconds` is at most 60. Short windows let a burst through (an event where everyone uploads at once from one network) and keep anyone over a limit waiting seconds, not an hour. Sessions are counted **before** Turnstile is asked, so a flood of session requests never reaches Cloudflare. A client address counts as itself for IPv4 and as its `/64` for IPv6, and is kept only as a hash. Every guest upload is also charged to the Forms service account's budget in core (100 uploads per 10 minutes and 2 GiB a day by default, shared by all guests; at 50 MiB a file that is about 40 files a day); a refusal there reaches the guest as `tooManyUploads` with core's `retryAfterSeconds`.

### Guest answers

Every guest answer is counted per client address and per form, with or without files, **before** Turnstile is asked: an answer refused here never spends its token, and a flood never reaches Cloudflare.

| Limit | Verified answer | Answer accepted without verification |
|-------|-----------------|--------------------------------------|
| Per client address and minute | `FORMS_GUEST_SUBMIT_IP_PER_MINUTE` (300) | 20 |
| Per form and minute | `FORMS_GUEST_SUBMIT_FORM_PER_MINUTE` (1000) | 60 |
| All forms per minute | none | 300 |

The verified limits are wide because an event's check-in form can get a few hundred answers within a minute from one network, and they are the only limits a deployment sets; raise them for such an evening. The other limits are constants in `GuestRateLimits`. An answer accepted without verification (see [Failure behavior](#failure-behavior)) is counted again against the tight limits, because during an outage nothing else stops a script. Over a limit, the answer is refused with `429` `tooManySubmissions` and `retryAfterSeconds`; the frontend waits and sends it again by itself.

When Redis cannot be reached, verified answers skip the counters, so a Redis outage does not lose answers, and unverified answers are refused with `503` `submitUnavailable`, because nothing would bound them.

An answer accepted without verification is saved as **`Flagged`** (`5`), whatever the form's review setting, and the guest is told it is under review (`PendingApproval`). Nobody checked that a person sent it or that the typed address belongs to them, so until a reviewer decides:

- it gets **no response copy mail**;
- it is reported to core as `pending`, so an Event form writes no ticket for it;
- it counts as waiting in the response counts and the pending reminders, and has its own status in the list filter.

Approving it sends the usual approval mail and reports it to core as `accepted`. Declining it, or archiving it (which declines it), sends **no mail**, because the address may be someone else's. A reviewer cannot move an answer into `Flagged`.

### Reason codes

Refusals use the usual envelope with the code in `data.reason`. Submit refusals also name the `questionId` and, where it applies, `scanResult` and `retryAfterSeconds`.

| `reason` | Status | When |
|----------|--------|------|
| `verificationFailed` | 400 | Turnstile refused the token, or none was sent |
| `guestUploadsDisabled` | 403 | Guest uploads are off, or the form takes no signed-out answers or has no file question. On submit: a file answer while guest uploads are off |
| `guestUploadsUnavailable` | 503 | Redis or core cannot be reached, or Cloudflare while a session opens. `retryAfterSeconds` is 5 unless core sent its own |
| `sessionExpired` | 410 | The session is missing, expired or belongs to another form |
| `tooManySessions` | 429 | The client address opened too many sessions this minute |
| `tooManyUploads` | 429 | The client address or the form reached its file count for this minute, or core's budget refused |
| `tooManySubmissions` | 429 | The client address or the form reached its answer count for this minute, see [Guest answers](#guest-answers) |
| `submitUnavailable` | 503 | An answer that would be accepted without verification while Redis cannot be reached. `retryAfterSeconds` is 5 |
| `sessionFileLimit` | 429 | The session used up its file count |
| `questionNotFound` | 400 | `questionId` is not a top-level file question of the form |
| `fileEmpty` | 400 | No file, or an empty one |
| `fileTooLarge` | 400 | Over the limit; on upload, `maxBytes` gives the limit that applied |
| `fileTypeNotAllowed` | 400 | Neither the extension nor the declared type is allowed, or core detected another type |
| `fileNameInvalid` | 400 | Core refused the file name |
| `fileScanning` | 409 | On submit: the scan has not finished |
| `fileRejected` | 400 | On submit: the scan rejected the file |
| `fileExpired` | 410 | On submit: the session does not hold the file, core purged it, or it is already linked. The status check answers `404` with this code for a file the session does not hold |

A closed form answers `410` with `reason: "closed"`, as the display payload does.

### Failure behavior

Uploads **fail closed**. Sessions and counters live in Redis, and every Redis call has a one-second budget; when Redis or core cannot be reached, the upload endpoints answer `503` instead of letting a file through unchecked. Opening a session also needs Cloudflare to answer.

Submit verification **fails open**. When Cloudflare does not answer after one retry (about six seconds in total), answers with a `5xx` or reports `internal-error`, Forms logs a warning and accepts the answer without verification, so a Cloudflare outage does not lose guest answers. A token Cloudflare refuses is always rejected, and so is every answer while siteverify returns a `4xx` (a block or rate-limit page): Cloudflare answered, so that is a refusal, not an outage. Answers accepted without verification face the tight limits in [Guest answers](#guest-answers). An answer with files still needs Redis and core, so its files fail closed.

A guest answer **without a token** is accepted only while Forms itself cannot reach Cloudflare. During a full outage the browser cannot load the widget, so it sends the answer without a token; Forms then checks siteverify itself and accepts the answer only when that check gets no reply. When Cloudflare answers, the missing token is the browser's own problem (an ad blocker, a firewall) and the answer is refused with `verificationFailed`, so leaving the token out never skips verification. The result of that check is kept for 60 seconds while Cloudflare is reachable and for 15 seconds while it is not; answers that arrive while it runs wait for that one check instead of starting their own. `GET /api/forms/turnstile` returns `{ enabled, reachable }` from the same check, so the page can tell an outage from a blocked script.

Core purges a guest file that is never linked after 24 hours; Forms runs no cleanup job of its own.

### Reviewing files

| Method | Endpoint | Answers |
|--------|----------|---------|
| `GET` | `/api/admin/forms/responses/{responseId}/files/{mediaId}` | `status` (`ready`, `scanning`, `rejected` or `deleted`), `isPrivate`, name, type, size, and `url` only for a public file |
| `POST` | `/api/admin/forms/responses/{responseId}/files/{mediaId}/link` | A five-minute download link core issues for the reviewer, sent with `Cache-Control: no-store` |

Both follow the rule for viewing the response: a collaborator, `skyforms:*`, or a share token covering the response through `?token=`. The media id must also be the answer of a file question in that response. A link is refused with `scanning` (`409`, with `retryAfterSeconds`), `rejected` (`410`, with `scanResult`), `deleted` (`404`), `subjectInactive` (`403`, core cannot issue a link for the reviewer's account) or `unavailable` (`503`).

### Client address

`UseForwardedHeaders` runs first in the pipeline and takes `X-Forwarded-For` only from `ForwardedHeaders:TrustedProxyRanges` (Compose: `TRUSTED_PROXY_RANGES`). Production sits behind Traefik on a private overlay network that rewrites the header to a single entry. The address feeds only the counters and Turnstile's `remoteip`; nothing is authorized by it.

### Rollout

1. **Core.** `answer_file_guest` needs private media and the malware scanner on that side, and the `forms` service account needs the `media:attach` role on the core client with `aud` `core` in Keycloak. Until then core refuses guest uploads and Forms answers `503`.
2. **Frontend.** Deploy the frontend with `NEXT_PUBLIC_TURNSTILE_SITE_KEY`, so every guest submission carries a token.
3. **Turnstile secret.** Set `TURNSTILE_SECRET_KEY` (and `TURNSTILE_ALLOWED_HOSTNAMES`) on Forms. From then on every guest submission needs a valid token; setting the secret before the frontend sends tokens rejects every guest answer with `verificationFailed`.
4. **Guest uploads.** Set `FORMS_GUEST_UPLOADS=on`.

### Test keys

Cloudflare's test keys work on any host name, `localhost` included. Site keys go to the frontend (`NEXT_PUBLIC_TURNSTILE_SITE_KEY`):

| Site key | Widget |
|----------|--------|
| `1x00000000000000000000AA` | Visible, always passes |
| `2x00000000000000000000AB` | Visible, always fails |
| `1x00000000000000000000BB` | Invisible, always passes |
| `2x00000000000000000000BB` | Invisible, always fails |
| `3x00000000000000000000FF` | Visible, forces an interactive challenge |

Secret keys go to Forms (`TURNSTILE_SECRET_KEY`):

| Secret key | Verification |
|------------|--------------|
| `1x0000000000000000000000000000000AA` | Always passes |
| `2x0000000000000000000000000000000AA` | Always fails |
| `3x0000000000000000000000000000000AA` | Fails as an already spent token |

Test tokens come back with host name `localhost` and action `test`, so with a test secret Forms skips the host name and action checks and logs a warning at startup. **A test secret must never reach production**: `1x0000000000000000000000000000000AA` accepts any dummy token. Outside the `Development` environment Forms therefore refuses to start with a test secret unless `Integrations:Turnstile:AllowTestSecret` is `true`.

> **Invisible mode:** Cloudflare enables the invisible widget only on the condition that the site's privacy policy references the [Turnstile Privacy Addendum](https://www.cloudflare.com/turnstile-privacy-policy/). Add that reference before the frontend switches to an invisible site key.

## API Endpoints

Paged lists clamp `Page` to at least 1 and `PageSize` to 1–100 and report the values they used. Form titles, template titles and workflow names hold at most 100 characters and may not be blank.

### Forms - Public

| Method | Endpoint | Description |
|--------|----------|-------------|
| `GET` | `/api/forms/{id}` | Get a form for display |
| `GET` | `/api/forms/{id}/meta` | Get public form metadata: `title`, `description` and `brand`. A form that is not open answers `410` with `title` and `brand` only, so its closed screen keeps the theme |
| `POST` | `/api/forms/responses` | Submit a response; a guest also sends `turnstileToken` and, with file answers, `guestUploadSession` |
| `GET` | `/api/forms/guest-uploads` | Guest upload capability: `{ maxBytes, types }` while guest uploads are active, `data: null` otherwise |
| `GET` | `/api/forms/turnstile` | Whether Turnstile is on and Forms can reach Cloudflare: `{ enabled, reachable }` |
| `POST` | `/api/forms/{id}/guest-uploads/sessions` | Open a guest upload session with a Turnstile token |
| `POST` | `/api/forms/{id}/guest-uploads` | Upload a guest file (`multipart/form-data` with `questionId` and `file`, header `X-Guest-Upload-Session`) |
| `GET` | `/api/forms/{id}/guest-uploads/{mediaId}` | Scan status of a file in the guest's upload session |
| `POST` | `/api/forms/responses/draft` | Save an authenticated user's response draft and keep its file answers linked in core (see [Signed-in answer files](#signed-in-answer-files)); a draft whose answers are all blank (empty text, list or object, `false`) deletes the stored one instead |
| `GET` | `/api/forms/responses/draft/{formId}` | Get an authenticated user's response draft with its `savedAt`; a stored draft with only blank answers is deleted and answers 404 |
| `DELETE` | `/api/forms/responses/draft/{formId}` | Delete an authenticated user's response draft |
| `GET` | `/api/forms/component-groups/{id}/meta` | Get shared component-group metadata; `sharedBy` carries the owner's id, name and photo, never the address |
| `GET` | `/api/forms/responses/{id}/meta` | Get shared response metadata; `sharedBy` carries the sharer's id, name and photo, never the address |

### Forms - Admin

| Method | Endpoint | Description |
|--------|----------|-------------|
| `GET` | `/api/admin/forms/` | List the current user's forms; `SortBy` accepts `updatedAt`, `status`, `responseCount`, `userRole`, `workflow`. `AllowMultiple` and `RequiresManualReview` match a form in a published workflow on the workflow's and the step's settings. Rows add `createdBy` (the owner), `pendingCount`, `lastResponseAt`, `closesAt` and `last7Days`, the counted responses of each of the last seven club days, oldest first and today last. Owner names come from core with three seconds to answer and are kept for two minutes, fifteen seconds when core did not answer; past the limit the row carries the owner's id without a name |
| `GET` | `/api/admin/forms/all` | List all forms for service administrators, with the same `workflow` reference and filters as the user's list. `Status` is `2` open, `1` closed or `0` deleted, and deleted forms appear only under their own filter; `Owner` is a user id or `orphaned`; `Search` matches the title or the start of the id; `SortBy` accepts `updatedAt`, `status`, `title`, `owner`, `responseCount`, `pendingCount`, `lastResponseAt`. Rows add `pendingCount`, `lastResponseAt` and `isOrphaned`; the page adds `summary` (`total`, `open`, `closed`, `deleted`, `orphaned`, `pending`) and `owners`, each with `formCount`, which ignore the filters. Owner names come from core and are kept for two minutes |
| `GET` | `/api/admin/forms/orphaned` | List forms left to `Silinmiş kullanıcı` by erased accounts, for service administrators, with the user's list filters |
| `POST` | `/api/admin/forms/` | Create a form |
| `POST` | `/api/admin/forms/studio` | Create a form from the studio's first edit, see [New forms](#new-forms) |
| `GET` | `/api/admin/forms/{id}` | Get form details, for everyone who may see the form; `workflow` carries the workflow's `allowMultipleRuns` and the step's `requiresManualReview`, and `access` what the caller may do, see [Authentication & Authorization](#authentication--authorization). The editor reads `/studio`, which needs edit rights |
| `PUT` | `/api/admin/forms/{id}` | Update a form; respondents' drafts are cleared when the status changes, a question changes type or the form gains a time limit, and never on a form that already had one, where the draft is what the provisional response is built from; answers `409` while the studio's working copy holds unpublished changes |
| `GET` | `/api/admin/forms/{id}/studio` | The studio's view of a form: `form` (as `GET /api/admin/forms/{id}`), `working` (`document`, `version`, `dirty`, `updatedAt`, `updatedBy`), the `published` document and `legacyDraft` |
| `POST` | `/api/admin/forms/{id}/studio/publish` | Publish the working copy, see [Publishing](#publishing) |
| `PUT` | `/api/admin/forms/{id}/collaborators` | Save the editing team at once, see [Editing team](#editing-team) |
| `GET` | `/api/admin/forms/{id}/comments` | List a form's comment threads, see [Comments](#comments) |
| `POST` | `/api/admin/forms/{id}/comments` | Start a thread on a question with `{ fieldId, body }` |
| `POST` | `/api/admin/forms/{id}/comments/{threadId}/replies` | Reply to a thread with `{ body }` |
| `PUT` | `/api/admin/forms/{id}/comments/{commentId}` | Edit your own comment with `{ body }` |
| `DELETE` | `/api/admin/forms/{id}/comments/{commentId}` | Delete a comment; the first comment takes its thread with it |
| `POST` | `/api/admin/forms/{id}/comments/{threadId}/resolve` | Mark a thread resolved |
| `POST` | `/api/admin/forms/{id}/comments/{threadId}/reopen` | Reopen a resolved thread |
| `GET` | `/api/admin/forms/{id}/comments/reads` | List your read markers on the form's threads as `{ threadId, readUntil }` |
| `POST` | `/api/admin/forms/{id}/comments/{threadId}/read` | Mark a thread read up to a comment with `{ commentId }` |
| `DELETE` | `/api/admin/forms/{id}` | Soft-delete a form |
| `POST` | `/api/admin/forms/{id}/restore` | Bring a soft-deleted form back, closed, for service administrators; `404` for a form that is not deleted. Drafts cleared by the deletion stay gone |
| `POST` | `/api/admin/forms/{id}/transfer` | Transfer ownership, see [Ownership transfer](#ownership-transfer) |
| `GET` | `/api/admin/forms/{id}/info` | Get form summary information, without archived answers; `access` tells what the caller may do |
| `GET` | `/api/admin/forms/{id}/draft` | Get a form editing draft; a draft that matches the saved form is deleted and answers 404, comparing schemas regardless of property order |
| `POST` | `/api/admin/forms/{id}/draft` | Save a form editing draft; needs edit rights on the form |
| `DELETE` | `/api/admin/forms/{id}/draft` | Delete a form editing draft |
| `GET` | `/api/admin/forms/{id}/responses` | List form responses; a response sent back for changes is listed only under its own status filter (`Status=6`), and `counts.returned` reports them. `AnswerQuestionId` with `AnswerValue` keeps those who gave that answer, by the rule in [Metrics and analytics](#metrics-and-analytics); `counts` follows that filter and timed attempts without an answer drop out. A row of a workflow step, answered or still a timed attempt, carries `workflow` with the step's `stage` and the submission's `round` |
| `GET` | `/api/admin/forms/{id}/responses/{responseId}/page` | The `page` of the list that holds a response, read with the list's own filters, order and page size, so a client that opens a response directly can show its neighbours; `404` when the filters leave it out |
| `GET` | `/api/admin/forms/{id}/responses/export` | Export responses to Excel, with dates in Istanbul time and statuses as the panel names them; the sheet is named after the form title without the characters Excel forbids |
| `GET` | `/api/admin/forms/{id}/metrics` | Get form metrics; the daily and hourly trends count Istanbul days and hours and label them in Turkish, see [Metrics and analytics](#metrics-and-analytics) |
| `GET` | `/api/admin/forms/{id}/analytics` | Get answer analytics, optionally narrowed by `Status`, `SinceDays`, `AnswerQuestionId` and `AnswerValue` |
| `GET` | `/api/admin/forms/{id}/analytics/questions/{questionId}/answers` | Page the answers to a question; accepts `Page`, `PageSize`, `Search` and the analytics filters |
| `GET` | `/api/admin/forms/metrics` | Get service-wide metrics |
| `GET` | `/api/admin/forms/responses/{id}` | Get one response |
| `GET` | `/api/admin/forms/responses/{responseId}/files/{mediaId}` | Metadata of a file answer, see [Reviewing files](#reviewing-files) |
| `POST` | `/api/admin/forms/responses/{responseId}/files/{mediaId}/link` | Five-minute download link for a private file answer |
| `POST` | `/api/admin/forms/responses/{id}/share` | Create or refresh a response share token |
| `POST` | `/api/admin/forms/responses/{id}/revoke-token` | Revoke a response share token |
| `PATCH` | `/api/admin/forms/responses/{id}/status` | Update response review status; on a workflow step `newStatus: 6` asks for changes, see [Changes requested](#changes-requested) |
| `POST` | `/api/admin/forms/responses/{id}/archive` | Archive a response |

### Workflows - Admin

| Method | Endpoint | Description |
|--------|----------|-------------|
| `GET` | `/api/admin/workflows` | List the current user's workflows, paged; accepts `Page`, `PageSize`, `Search`, `SortDirection`, and `ShowArchived`, which must be `true` for archived workflows to appear; each row carries `runs`, see [Tracking applications](#tracking-applications) |
| `GET` | `/api/admin/workflows/orphaned` | List workflows left to `Silinmiş kullanıcı` by erased accounts, for service administrators, with the same parameters |
| `POST` | `/api/admin/workflows` | Create a workflow with an empty draft |
| `GET` | `/api/admin/workflows/{id}` | Get the workflow with its draft and published versions, the number of running applications (`activeRunCount`), and `canEdit`, which is `true` only for the owner: a service administrator may read a workflow but not change it |
| `PUT` | `/api/admin/workflows/{id}` | Update name, description, and repeat-run setting |
| `PUT` | `/api/admin/workflows/{id}/intake` | Set the intake (`0` open, `1` closed to new applications, `2` closed) from a body such as `{ "intake": 1 }` |
| `PUT` | `/api/admin/workflows/{id}/definition` | Replace the draft graph as a whole, refusing what the database would reject (see [Publishing](#publishing)); each node may carry an optional canvas `position` `{ x, y }` that is stored and echoed back untouched, and an optional `requiresManualReview` that falls back to the form's own setting; a graph identical to the published version removes the draft instead of storing a copy |
| `GET` | `/api/admin/workflows/{id}/available-forms` | Forms usable as steps, with their review setting and a reason when they are not eligible |
| `GET` | `/api/admin/workflows/available-forms` | The same list before a workflow exists, judged as for a new workflow that runs once, so a client can pick the steps first and create the workflow with them |
| `POST` | `/api/admin/workflows/{id}/validate` | Report what would block publishing |
| `POST` | `/api/admin/workflows/{id}/publish` | Publish the draft and archive the previous version |
| `POST` | `/api/admin/workflows/{id}/save` | Save the name, settings, graph and changed forms in one transaction, publishing the graph when it changed, see [Saving from the studio](#saving-from-the-studio) |
| `GET` | `/api/admin/workflows/{id}/versions` | List every version with its status |
| `GET` | `/api/admin/workflows/{id}/runs/overview` | Count running applications per step, finished ones by result and by the step they ended on, the routes taken, and how long getting through each step takes, see [Tracking applications](#tracking-applications) |
| `GET` | `/api/admin/workflows/{id}/runs` | List applications, paged; accepts `Page`, `PageSize`, `Filter` (`0` running, `1` waiting for review, `2` finished), `NodeKey`, and `State` |
| `DELETE` | `/api/admin/workflows/{id}` | Archive the workflow and close it for good: applications waiting for their applicant stop, step forms close, answers awaiting review stay reviewable (see [Intake](#intake)); a service administrator may archive one left to `Silinmiş kullanıcı` |
| `POST` | `/api/admin/workflows/{id}/transfer` | Transfer ownership together with the step forms, see [Ownership transfer](#ownership-transfer) |
| `POST` | `/api/admin/workflows/runs/{instanceId}/void` | Void an application so the person can start over, see [Voided applications](#voided-applications) |

### Component Groups - Admin

| Method | Endpoint | Description |
|--------|----------|-------------|
| `GET` | `/api/admin/forms/component-groups` | List the current user's component groups. Each group, here and in the other responses below, carries `updatedAt`: when it was last saved, or created if never |
| `GET` | `/api/admin/forms/component-groups/orphaned` | List component groups left to `Silinmiş kullanıcı` by erased accounts, for service administrators |
| `GET` | `/api/admin/forms/component-groups/{id}` | Get component-group details |
| `POST` | `/api/admin/forms/component-groups` | Create a component group |
| `PUT` | `/api/admin/forms/component-groups/{id}` | Update a component group |
| `DELETE` | `/api/admin/forms/component-groups/{id}` | Delete a component group; the row stays archived and its share token is revoked |
| `GET` | `/api/admin/forms/component-groups/{id}/draft` | Get the owner's editing draft of a component group; a draft that matches the saved group is deleted and answers 404 |
| `POST` | `/api/admin/forms/component-groups/{id}/draft` | Save the owner's editing draft for seven days; saving or deleting the group drops it |
| `DELETE` | `/api/admin/forms/component-groups/{id}/draft` | Delete the owner's editing draft |
| `POST` | `/api/admin/forms/component-groups/{id}/share` | Create or refresh a share token |
| `POST` | `/api/admin/forms/component-groups/{id}/clone` | Clone a shared component group |
| `POST` | `/api/admin/forms/component-groups/{id}/transfer` | Transfer ownership, see [Ownership transfer](#ownership-transfer) |

## Authentication & Authorization

- **Incoming bearer validation:** JwtBearer validates tokens against the Keycloak issuer and the `forms` audience. A request without an `Authorization` header is anonymous; one whose header does not validate gets `401`, even on anonymous endpoints, instead of being treated as anonymous.
- **Current user:** The user ID comes from the token's `sub`. Provider roles are translated once, right after authentication, into Forms permissions by `ProviderRoleClaims`, the only code that knows Keycloak's `resource_access` shape: `Authentication:Roles:PlatformAdmin` (`skyforms:*`) makes a service administrator and `Authentication:Roles:AccountErasure` (`skyforms:account:erase`) lets core erase accounts and `Authentication:Roles:ResponsesRead` (`skyforms:responses:read-service`) lets core read responses, all looked up under the clients in `Authentication:Roles:Clients` (`forms` and the legacy `dotnet`). A role left empty is granted to nobody, and a permission claim carried inside a token is ignored. Services ask `ICurrentUser.IsPlatformAdmin`.
- **Sign-in:** `/api/admin/*`, starting a timed attempt and response drafts require a validated token whose `sub` is a GUID, enforced once at the route group instead of in each handler. The pipeline answers `401` and `403` in the usual envelope; the service-administrator lists (`forms/all` and the `orphaned` lists) use the `platform-admin` policy.
- **Studio hub:** `/hubs/studio` takes the token from the `access_token` query value, because a browser cannot set headers on a WebSocket. The connection closes when the token expires and the client reconnects with a new one; the account gate runs on every hub call instead of once per HTTP request.
- **External user data:** User details are fetched from core (`Integrations:SkylabCore:BaseUrl`, Compose DNS `http://core:8080`) through an Application abstraction and Infrastructure HTTP adapter.
- **Service authentication:** SkyMail and core calls use a client-credentials token of the service account in `Authentication:ServiceAccount` (a Keycloak client at SKY LAB). On core's `core` client that service account needs `ticket:forms` for response notifications and `media:attach` for guest uploads, their links to responses and reviewers' read links.
- **Authorization:** What each form role may do is decided in one place, `FormAccess` in the Domain; services ask it instead of comparing roles themselves:

| Action | Viewer | Editor | Owner | Service administrator without a role |
|---|---|---|---|---|
| See the form, its answers, files, analytics, exports, mail audience and short link | ✓ | ✓ | ✓ | ✓ |
| Decide on answers: approve, decline, ask for changes, archive, share; extend, accept or close timed attempts | ✓ | ✓ | ✓ | |
| Open the form in the editor, manage its short link | | ✓ | ✓ | ✓ |
| Edit the form, void a workflow application | | ✓ | ✓ | |
| Delete the form | | | ✓ | |

A **Viewer** is a response viewer: they handle answers but never change the form. A workflow's owner may also void its applications.

`GET /api/admin/forms/{id}` and `/info` answer with `access` (`canViewResponses`, `canHandleResponses`, `canEdit`), read from this table for the caller. A client asks it instead of comparing role numbers, because a service administrator has no role on the form and may still see its answers.

## Ownership transfer

The owner of a form, component group or workflow hands it to another user with `POST …/{id}/transfer` and a body such as `{ "userId": "…" }`. A service administrator (`skyforms:*`) can do the same only for items left to `Silinmiş kullanıcı` by an erased account, never for an active user's items; the `…/orphaned` lists show them.

- The new owner must be an active core user. When the user directory cannot be read (core down or not configured) the transfer answers `503` instead of saying the person does not exist. On a form the previous owner stays as an editor; a `Silinmiş kullanıcı` owner row is removed.
- A form that is a step of a workflow that is not archived moves only with its workflow (`409`). Transferring a workflow also moves the previous owner's step forms of every version, because publishing requires the workflow owner to own its step forms.
- A component group's share link is revoked, so it never shows the new owner as the one who shared it.
- When nobody takes over a workflow left to `Silinmiş kullanıcı`, a service administrator may archive it.

## Getting Started

### Prerequisites

- [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- [PostgreSQL](https://www.postgresql.org/download/)
- [Redis](https://redis.io/)

### Environment Setup

Create the local Compose environment file from the tracked template:

```powershell
# PowerShell
Copy-Item .env.example .env
```

```bash
# Bash
cp .env.example .env
```

Edit `.env` before starting Docker. The local `.env` file is ignored by Git. Fill in `KEYCLOAK_TOKEN_URL`, `KEYCLOAK_CLIENT_ID` and `KEYCLOAK_CLIENT_SECRET`: Compose connects core and SkyMail, and Forms does not start without the service account it calls them with.

### Running Locally

The code has no SKY LAB defaults, so a local run needs its settings, in environment variables or in the ignored `src/Forms.Api/appsettings.Development.json`. The minimum, with core and SkyMail off:

```json
{
  "ConnectionStrings": { "Forms": "Host=localhost;Port=5432;Database=forms_db;Username=forms;Password=postgres" },
  "Redis": { "ConnectionString": "localhost:6379,defaultDatabase=1" },
  "Cors": { "AllowedOrigin": "http://localhost:3000" },
  "Authentication": {
    "Issuer": "https://e.yildizskylab.com/realms/e-skylab-sandbox",
    "Roles": { "Clients": [ "forms", "dotnet" ], "PlatformAdmin": "skyforms:*", "AccountErasure": "skyforms:account:erase", "ResponsesRead": "skyforms:responses:read-service" }
  },
  "AccountAccessGate": { "Mode": "off" }
}
```

To reach core and SkyMail, add `Integrations:SkylabCore:BaseUrl`, `ShortLinks:FormsPublicUrl`, `Integrations:SkyMail:BaseUrl`, the `FormMail` template keys and `Authentication:ServiceAccount`; see [Configuration](#configuration).

```bash
# Restore dependencies
dotnet restore src/Forms.sln

# Build
dotnet build src/Forms.sln

# Run the application
dotnet run --project src/Forms.Api
```

Database migrations run automatically on startup. In the `Development` environment (the `dotnet run` profiles set it), Swagger UI is available at the application's `/swagger` path; other environments do not serve it.

### Docker Compose

```bash
docker compose up --build
```

The Compose file runs only the Forms API. Start shared Postgres and Redis first (`core-backend` `make data-up`, network `skylab`). Internal URLs are Compose DNS (`postgres:5432`, `redis:6379`, `http://core:8080`, `http://skymail:3000`).

### Docker Image

```bash
docker build -f src/Dockerfile -t skylab-forms-api src
```

## Configuration

Forms reads every setting through .NET configuration: `appsettings.json`, then environment variables, where `__` separates the levels of a key (`Authentication__Issuer` sets `Authentication:Issuer`). Each section is bound to an options class and checked when the service starts, before migrations run, so a missing or invalid value stops startup with the key's name. The code holds no SKY LAB address or name: `docker-compose.yml` holds SKY LAB's values and translates the short variables a deployment sets into these keys.

A provider whose address is not set is off, and Forms logs at startup what that turns off. Without core there are no people's names, answer files or short links; without SkyMail there is no mail; without RabbitMQ no event is published; without a Turnstile secret guest answers are not checked and guest uploads stay off. Forms, its answers and workflows work either way.

| Setting | Compose variable | Description | Required |
|---|---|---|---|
| `ConnectionStrings:Forms` | `FORMS_DB_PASSWORD` | PostgreSQL connection string; Compose builds it for `postgres:5432` | Yes |
| `Redis:ConnectionString` | | Redis connection string; Compose uses logical DB 1 on the shared instance | Yes |
| `Authentication:Issuer` | `AUTH_ISSUER` | Incoming-token issuer; sandbox uses `https://e.yildizskylab.com/realms/e-skylab-sandbox` | Yes; Compose defaults to the production realm |
| `Authentication:Audience` | `AUTH_AUDIENCE` | Incoming-token audience | `appsettings.json` sets `forms` |
| `Authentication:Roles:Clients`, `:PlatformAdmin`, `:AccountErasure`, `:ResponsesRead` | | Provider roles that grant Forms permissions, see [Authentication & Authorization](#authentication--authorization) | No, then nobody holds a permission; Compose sets SKY LAB's roles |
| `Authentication:ServiceAccount:TokenUrl`, `:ClientId`, `:ClientSecret` | `KEYCLOAK_TOKEN_URL`, `KEYCLOAK_CLIENT_ID`, `KEYCLOAK_CLIENT_SECRET` | Client-credentials account for calls to core and SkyMail; `:Scope` defaults to `openid` | While core or SkyMail is set |
| `Cors:AllowedOrigin` | `ALLOWED_ORIGIN` | Origin of the frontend, like `https://forms.example.org`, without a path; empty allows no cross-origin call | No |
| `ForwardedHeaders:TrustedProxyRanges` | `TRUSTED_PROXY_RANGES` | Comma-separated CIDRs or addresses whose `X-Forwarded-For` is trusted; empty trusts none | No; Compose trusts `10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,127.0.0.0/8,::1/128,fc00::/7` |
| `AccountAccessGate:*` | `ACCOUNT_ACCESS_*` | See [Account access gate](#account-access-gate) | `Mode` is |
| `Integrations:SkylabCore:BaseUrl` | `CORE_URL` | Core API (`GET /v1/users/:id`, Bearer `aud=core` + `users:read`; guest files under `/v1/media` need `media:attach`) | No, core is off; Compose uses `http://core:8080` |
| `ShortLinks:FormsPublicUrl` | `FORMS_PUBLIC_URL` | Public address of the forms site; a form's short link points to `{FormsPublicUrl}/{formId}` | While core is set; Compose uses `https://forms.yildizskylab.com` |
| `Integrations:SkyMail:BaseUrl` | `SKYMAIL_URL` | SkyMail API | No, mail is off; Compose uses `http://skymail:3000/v1/` |
| `FormMail:FormCopyTemplateKey` | `FORMMAIL_FORM_COPY_TEMPLATE_KEY` | Submitted-form copy: SkyMail template key; empty turns the mail off. A guest's unverified address gets one copy per form and at most `FormMail:GuestCopyDailyLimit` (default 3) a day, counting `+tag` and Gmail dot variants as one inbox | No; Compose uses `forms.form-copy` |
| `FormMail:StatusChangedTemplateKey` | `FORMMAIL_STATUS_CHANGED_TEMPLATE_KEY` | Review status mail; empty turns it off | No; Compose uses `forms.status-changed` |
| `FormMail:PendingReminderTemplateKey` | `FORMMAIL_PENDING_REMINDER_TEMPLATE_KEY` | Pending response reminder; empty turns it off | No; Compose uses `forms.pending-reminder` |
| `FormMail:AttemptUpdateTemplateKey` | `FORMMAIL_ATTEMPT_UPDATE_TEMPLATE_KEY` | Timed task updates (reminder, extension, expiry, accept, close); empty turns them off and the team's remind action is refused | No; Compose uses `forms.attempt-update` |
| `Integrations:Turnstile:SecretKey` | `TURNSTILE_SECRET_KEY` | Cloudflare Turnstile secret. Empty turns Turnstile off: guest answers are not checked and guest uploads stay off | No |
| `Integrations:Turnstile:AllowedHostnames` | `TURNSTILE_ALLOWED_HOSTNAMES` | Comma-separated host names a Turnstile token must come from; empty skips the check. While a secret is set, an entry with a scheme or port stops startup | No |
| `Integrations:Turnstile:AllowTestSecret` | | `true` lets a Cloudflare test secret run outside `Development` | No |
| `GuestUploads:Mode` | `FORMS_GUEST_UPLOADS` | Guest file uploads, exactly `off` or `on`. Active only together with a Turnstile secret, see [Guest uploads and Turnstile](#guest-uploads-and-turnstile) | No, `off` |
| `GuestUploads:IpSubmitsPerMinute` | `FORMS_GUEST_SUBMIT_IP_PER_MINUTE` | Guest answers one client address may send per minute, all forms together, from 1 to 100000 | No, `300` |
| `GuestUploads:FormSubmitsPerMinute` | `FORMS_GUEST_SUBMIT_FORM_PER_MINUTE` | Guest answers one form may receive per minute, from 1 to 100000 | No, `1000` |
| `RABBITMQ_HOST` | `RABBITMQ_HOST` | RabbitMQ host that takes the events on `forms.events`. Read under the same root names as the other services' RabbitMQ settings, not as a section. Empty turns publishing off | No |
| `RABBITMQ_PORT`, `RABBITMQ_VHOST` | `RABBITMQ_PORT`, `RABBITMQ_VHOST` | AMQP port (default `5672`, with TLS `5671`) and virtual host | `RABBITMQ_VHOST` while the host is set; Compose uses `skylab` |
| `RABBITMQ_TLS`, `RABBITMQ_CA_CERT_FILE` | `RABBITMQ_TLS`, `RABBITMQ_CA_CERT_FILE` | `true` connects over TLS: the broker's certificate must name `RABBITMQ_HOST` and chain to a CA in the PEM file `RABBITMQ_CA_CERT_FILE` (without it, to the system's roots); a broker that cannot show both is treated as down, never reached in plain. With TLS the port may not be `5672` | No, plain AMQP |
| `RABBITMQ_USERNAME`, `RABBITMQ_PASSWORD` | `RABBITMQ_USERNAME`, `RABBITMQ_PASSWORD` | Forms' RabbitMQ login; it may only publish on `forms.events` | While the host is set |

FormMail template keys without a mail provider stop startup, since the mails they name could never be sent.

Database access uses an automatic retry strategy with five retries and a maximum ten-second delay.

Token validation fails closed when the issuer's discovery document or JWKS cannot be loaded, so the container must reach `${Authentication:Issuer}/.well-known/openid-configuration`.

## Database Migrations

```bash
dotnet ef migrations add MigrationName \
  --project src/Forms.Infrastructure \
  --startup-project src/Forms.Api
```

Adding a migration needs no settings: `dotnet ef` builds the DbContext from `DesignTimeFormsDbContextFactory` without opening a database. The service applies pending migrations itself at startup.

## Validation

```bash
dotnet build src/Forms.sln -c Release
dotnet list src/Forms.sln package --vulnerable --include-transitive
```

See [FRONTEND.md](FRONTEND.md) for the client-side contracts and [CONTRIBUTING.md](CONTRIBUTING.md) for architectural boundaries and contribution rules.
