# Database access: rules, measurement and decisions

How a request reaches the database in this system, how to measure it, and the rules every module follows so a page costs only
the queries it needs. Written after a measured review of the request path (EF Core 8, SQL Server, one DbContext per module, one
database, one connection string).

## What a request costs (the path)

1. **Token check** (`ActiveUserTokenValidation`, runs on every authenticated request, before the endpoint):
   * one read for the session and its user (primary-key lookup, projected, not tracked);
   * one write (`UPDATE ... LastSeenAtUtc/LastActivityAtUtc`) **only when the read says it is due** (at most once per 30 s per user;
     polling requests with `X-Background-Request` never move the idle clock);
   * the user's effective permissions: roles + direct grants/denials in ONE statement, groups (only when the feature is on), and posts
     (one statement for a user with no post, three for a post holder). The claims in the token are replaced by these on every request,
     so granting, denying or removing access, closing a session or disabling an account takes effect on the very next request.
2. **Authorization**: policy check against those claims (no database).
3. **The endpoint**: only its own queries.

`RequestSessionSnapshot` (scoped = one request) keeps what step 1 already read, so `GET /auth/sessions/current` and `GET /auth/me`
do not read it again. It is never shared between requests or users and is empty outside an HTTP request.

## Measuring: `Diagnostics:Database`

Off by default; while off nothing is subscribed and nothing is measured. To find the request that does too much:

```
Diagnostics__Database__Enabled=true
Diagnostics__Database__ServerTimingHeader=true     # optional: shows in the browser's network panel
```

Each request then logs one line (Information, logger `Nexus.DatabaseDiagnostics`):

```
DB GET /api/portfolio/overview -> 200 in 76 ms: sql=9 (db 16 ms) opens=9 closes=9 contexts=6 [NexusCorex1,OrgStructurex1,...]
  saves=0 (empty 0) tracked<=0 repeated=0; before the endpoint: 8 ms, sql=3 (db 4 ms) trace=0HNQ...
```

* `sql` / `db ms`: statements executed and their summed database time; `opens`/`closes`: logical connection opens (the pool reuses the
  physical connection; the count is the number of times a request asked for one);
* `contexts`: DbContext instances created, by type; `saves (empty n)`: SaveChanges calls and those that wrote nothing;
* `tracked<=`: the most entities any one context was tracking (a read that shows tens of thousands means it should project / `AsNoTracking`);
* `repeated`: statements run more than once with the same values - each is also logged as a warning with its text (never its values);
* `before the endpoint`: time and SQL spent in the token check and authorization.

It listens to EF Core's own diagnostic events, so no per-context registration is needed and a new module is covered automatically. Query
strings, parameter values and connection strings are never logged.

## Rules for a module

* **Read only what the screen prints**: project to a DTO/row, `AsNoTracking` (or a projection, which is never tracked). Never load an
  entity (with its long texts) to show a name, and never load a table to count it - count, `Any`, group-by in the database.
* **Filter by who may see it in the database** (the `*VisibilityScope` records), not after loading everything.
* **No query in a loop**: ask for all ids in one `Contains(...)` query (`ListByIdsAsync`, `ListApprovedIdsAsync` are the pattern).
* **One module's queries one after the other** (`await a; await b;`), not `Task.WhenAll` over several DbContexts: every module has its own
  DbContext, so overlapping them takes one pooled connection each for a single request. 24 concurrent clients used 64 connections
  doing that and 26 after; the pool (100) is what runs dry first under many users.
* **A read never calls `SaveChanges`.** A background service saves only when something changed.
* **An index needs a measurement**: `SET STATISTICS IO ON` before/after, the size, a model declaration, a start-up helper
  (`*SchemaUpgrade`), a script in `docs/upgrade`, and a test that the three agree (see `DashboardIndexTests`).
* Dates in `ORDER BY` on SQLite (tests) cannot be `DateTimeOffset`: sort the projected rows in memory (they are already small).

## Decisions

| Question | Decision | Why |
|---|---|---|
| Is one `Opening/Closed connection` pair a new physical connection? | No | SqlClient pools by connection string; all PM modules use the same `DefaultConnection`, so one pool. The log line is a logical open. |
| DbContext pooling (`AddDbContextPool`) | **Not adopted** | Measured gain about 0.35 ms per context instance (3-6 per request). But every context takes the request-scoped `ITenantScope` in its constructor and the options use scoped interceptors (`AuditingInterceptor`, `DomainEventDispatchInterceptor`); a pooled instance would keep the first request's scope. It needs a redesign (singleton interceptors, tenant read from the accessor per query), and the gain is under 10 % of a request. |
| One connection for the whole request / a global connection | No | Holds a pooled connection while the request does CPU work; breaks concurrency and the module boundaries. |
| MARS, bigger `Max Pool Size`, longer timeouts | No | They hide the problem; the fix was fewer connections per request. |
| Cache of permissions / sessions between requests | **Not added** | The check must see a revoked session, a removed permission or a disabled account on the next request. Any cache would need invalidation on every one of those writes, in every instance. With the check now at 3 small indexed queries (about 4 ms) it is not worth the risk. |
| Cache of the dashboard | Browser side only (30 s, dropped by exactly the writes that change it: `services/readCache.ts`) | Per-user data; a server cache would need user and tenant keys and invalidation. |
| `EventsDbContext SaveChanges` with 0 entities | Fixed | It was the 30 s reminder service (not a request): it saved on an empty tracker every tick. It saves only when a reminder was marked, and reads only events that can still be reminded. |

## Remaining

* `GET /api/org-structure/me` loads the organization snapshot (units, posts, appointments, ...) to place one user: 12 statements. It runs
  once per page load, not per navigation. A targeted query for the user's placement (or a snapshot cache invalidated on organization
  changes, with a short expiry for multi-instance) is the next step.
* The portfolio overview returns every visible project and action (no page size) - it is one request by design; at 10,000 projects /
  27,000 actions its time is mostly serialization. Paging or virtualizing the list is a UI decision.
* The daily agenda takes three statements for a day with more than 200 items (probe, count, newest 200); a window-function count would make it two.
