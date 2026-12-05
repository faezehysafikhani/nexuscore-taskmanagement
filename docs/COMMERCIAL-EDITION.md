# TM Commercial edition: features, switches and isolation

Everything below runs **only on `TM-Commercial-Api`**. A feature is on when `Edition:Commercial=true` (set only in
`TM-Commercial-Api/appsettings.json`) or when `Edition:Features:<Name>=true`; a commercial host can switch one off with
`Edition:Features:<Name>=false`. With no configuration every feature is off and its routes answer 404, its tables are not created,
and the UI hides its screen (the UI reads `/api/platform/edition`).

| Feature flag | What it is | Routes | Own tables |
|---|---|---|---|
| `ExecutiveDashboard` | Organization at a glance: open / overdue / in review, 90-day on-time share, SLA, 8-week trend | `GET /api/task-management/insights/overview` | none |
| `TaskPlanning` (existing) | Gantt view with dependencies, critical path and "what if X slips" | `GET /api/task-management/insights/dependency-graph` | none |
| `AuditTrail` | Who changed what and when (needs `audit_logs.view`) | `GET /api/task-management/insights/changes` | none |
| `TeamCapacity` | Open tasks, remaining estimated time, capacity and room per subordinate | `GET /api/team-capacity` | none |
| `DeadlineExtensions` | Responsible asks for more time, the task's creator approves or rejects | `/api/deadline-extensions` | `commercial_work.DeadlineExtensionRequests` |
| `TaskPool` | Creator posts an unassigned task, anyone takes it (atomic claim), capacity warning | `/api/task-pool` | `commercial_work.PoolTasks` |
| `PerformanceReport` | Completed / on time / late / returned from review per subordinate | `GET /api/team-performance` | none |
| `Escalation` | Attention list: overdue, idle, stuck in review, due soon and unstarted (read-only, no messages sent) | `GET /api/team-attention` | none |
| `PendingStatus` | «در انتظار»: a fifth task status tied to the blocker (held like paused; set by registering a blocker, left by clearing it or changing status) | the existing status routes | none (status value 4) |
| `Okr` | Objectives, key results (numeric with check-ins, or task-linked), pace against the period | `/api/okr` | `commercial_work.Objectives`, `KeyResults`, `KeyResultTasks`, `KeyResultCheckIns` |

## Who sees what (permissions)

Public to everyone with `Tasks.View`: Gantt view, deadline extensions (own requests / requests on one's own tasks), task pool,
OKR (reading; changing needs `Tasks.Edit` and being the objective's owner or creator).

Management views need their own permission **in addition to** `Tasks.View`, granted through roles or posts. They are defined only on the
commercial host (`AddCommercialPermissions`), so no other host lists them:

| Permission | Opens |
|---|---|
| `Insights.ViewDashboard` | Executive dashboard |
| `TeamCapacity.View` | Team capacity |
| `TeamPerformance.View` | Performance report |
| `TeamAttention.View` | Attention (escalation) list |
| `audit_logs.view` (existing) | Audit trail |

After deploying, grant these to the managers' roles/posts; until then only users who hold them (e.g. an administrator role that gets
all permissions) see these menus. The UI hides the menu entries without the permission (fail closed) and the server refuses with 403.

## Isolation rules (and the tests that hold them)

* New code lives in `Nexus.Integrations.TeamCapacity`, `Nexus.Integrations.TeamPerformance` and `Nexus.Integrations.CommercialWork`,
  referenced **only** by `TM-Commercial-Api`. The insights routes (dashboard, dependency graph, audit trail) are in the shared Task
  Management module but are mapped only when their flag is on. `CommercialIsolationTests` fails if another host or project references,
  wires or enables any of this.
* Routes are mapped only if `IEditionFeatures` exists **and** the flag is on (fail closed). Each feature has gating tests.
* No existing table, column, endpoint or audit recording was changed. New tables live in their own schema, `commercial_work`, in
  their own `CommercialWorkDbContext`, and are created at start-up (idempotent SQL) **only for the features that are on**.
* Reads of other people's tasks (`IgnoreQueryFilters`) always apply the tenant and the organization-structure rule by hand
  (subordinates only). OKRs are readable by the whole organization by design.
* No app / messenger notifications are sent by any of these features. Approving an extension moves the due date through the task
  itself, so the ordinary due-date notice and task history apply.

## Rules worth knowing

* **Deadline extension**: only a responsible person asks (not the creator); only the task's creator (`OwnerUserId`, else
  `CreatedByUserId`) decides; one open request per task (also a unique index); a rejection needs a reason; an approval may grant less
  than asked, never more.
* **Task pool**: only the creator posts, only a task with nobody responsible; claiming is one conditional update, so two people at
  once cannot both win; the capacity warning compares the task's estimate with a 44-hour week minus what the taker already holds.
* **Escalation** only lists. For automatic escalation use the existing automation rule "overdue -> hand to manager".

## Known limits

* No deputy / stand-in for deciding extensions; the pool is open to the whole organization (not per company or unit).
* The extension's new date is not checked against the work calendar.
* A manager can click an attention item only if the task is in their loaded task list.
* Audit "before -> after" is shown only where the logged details have that form.

## Switching a feature off / rolling back

Set `Edition:Features:<Name>=false` (or remove `Edition:Commercial`) and restart: routes and screens disappear, data stays in the
`commercial_work` tables untouched. To remove the data, drop the tables (they are referenced by nothing else).

## Verification done

Unit and composition tests (xUnit): all gating, rules and isolation tests above, plus the existing suites. UI: `npm run lint`,
`npm test`, `vite build`. **Not done:** manual testing in a browser and against a real SQL Server (the schema SQL for the
`commercial_work` tables was exercised through SQLite model creation only) — do this before a production rollout.
