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

## Plans and subscriptions (`Plans`, phases 1-2)

Turns the commercial features into something sold: a **plan** is a bundle of limits and features, an organization's **subscription**
says which plan it has and until when. Project `Nexus.Integrations.Plans` (own tables, schema `plans`: `Plans`, `Subscriptions`),
referenced only by `TM-Commercial-Api`; switched on by `Edition:Features:Plans` (on with `Edition:Commercial`).

* **Starting plans** (created once, an admin edits them; prices are test values in tomans): `basic` (15 users, 5 GB, no sold feature),
  `professional` (100 users, 50 GB: Gantt, deadline extensions, pool, dashboard, capacity, performance, attention), `enterprise`
  (no limits, every sold feature) and the hidden `trial` (14 days, every sold feature).
* **Sold features** (`PlanFeatures.Sellable`): ExecutiveDashboard, TaskPlanning, AuditTrail, TeamCapacity, DeadlineExtensions, TaskPool,
  PerformanceReport, Escalation, Okr, PendingStatus, Automation, Webhooks. Anything else a host runs (identity security, custom
  statuses, ...) is not decided by the plan.
* **How it is enforced**: the host's edition flag stays the upper bound; a feature is on for an organization only if the host runs it
  **and** its plan includes it. `PlanGateMiddleware` (after authentication) reads the organization's plan once per request, answers
  403 `plan_feature_required` on the routes of a feature the plan lacks, and `PlanAwareEditionFeatures` narrows every in-code feature
  check (and `/api/platform/edition`, so the UI hides the menus) for that request. Plan changes reach the gate at once; otherwise it
  refreshes every 30 seconds. Background jobs, which have no request, use the host's answer.
* **Limits**: assigning a plan writes its user / space limits and end date to the organization's existing membership, whose end is the
  plan's end **plus 7 grace days**, so the existing "no new users / files when expired" rule applies after the grace.
* **Status**: `Legacy` (no subscription: every feature the host runs, nothing changes for existing organizations), `Active`, `Trial`,
  `Grace` (7 days past the end: everything works, with a warning), `ReadOnly` (after that: sold features are off and writes under
  `/api/task-management`, `/api/deadline-extensions`, `/api/task-pool`, `/api/okr` answer 403 `subscription_expired`; reading, the board's
  read-only POST, the membership and plans routes and signing in keep working so the organization can renew).
* **Trial**: once per organization, 14 days. **Renewal** of the same plan continues from its end. **Moving to a smaller plan** is refused
  while the organization uses more users or space than the new plan allows.
* **Orders (phase 2)**: an organization's `Membership.Manage` holder orders a public plan for 1, 3, 6 or 12 months (12 uses the yearly
  price). The order stores subtotal, tax (`Plans:TaxPercent`, default 10) and total; one open order per organization (unique index);
  refused up front if the organization already uses more users / space than the plan allows. The owner can cancel while it is open.
  The seller (permission **`Plans.Manage`**, commercial host only, never given to customers) approves (conditional update, so one
  approval wins; the plan starts like a renewal) or rejects (a reason is required). If the plan cannot be given at approval time the
  order goes back to waiting. No real payment yet: the seller approves after being paid.
* **Routes** (`/api/plans`): `GET catalog`, `GET subscription`, `POST subscription/trial`; orders: `GET|POST orders`,
  `POST orders/{id}/cancel`; seller (`Plans.Manage`): `GET|POST|PUT admin/plans`, `GET admin/orders`, `POST admin/orders/{id}/approve|reject`,
  `PUT admin/tenants/{tenantId}/subscription`. (The direct `PUT subscription` of phase 1 is gone.)
* **Sandbox payment and invoices (phase 3)**: with `Plans:Gateway = "Sandbox"` (set in `TM-Commercial-Api/appsettings.json`; remove it
  when a real gateway exists) an open order can be paid online: `POST orders/{id}/pay` starts an attempt, `POST payments/{id}/sandbox
  {success}` finishes it (no real money; the UI asks "was it successful?"). Success takes the order with the same conditional update
  as a seller approval (two attempts cannot both win), starts the plan and issues the **invoice**; a failed attempt leaves the order
  open for another try. Every approved order, paid online or approved by the seller, gets one invoice (unique per order) numbered
  `INV-<year>-<5 digits>` with subtotal, tax and total apart. Routes: `GET gateway`, `GET invoices` (own), seller `GET admin/invoices`.
  The UI lists invoices with a print page. Tables `Payments`, `Invoices` are created with the others.
* **Changing plans (phase 4)**: renewing the plan the organization has continues from its end at the full price. Moving to another plan
  (up or down) starts today and **credits the unused rest** of the paid plan (days left x its monthly price / 30, never more than the new
  price; a trial has nothing to credit); the order and the invoice show the credit, and tax is on the price after it. A smaller plan is
  still refused while the organization uses more than it allows. `GET orders/quote?planCode&months` gives the price before ordering
  (the UI shows it in the confirmation). People with `Membership.Manage` see a banner when the plan ends within 14 days, is in its
  grace days, or has ended (read-only). Columns `Credit` on Orders and Invoices are added to existing tables at start-up.
* **Where it is in the UI**: the sign-in page has «مشاهده‌ی پلن‌ها و خرید», which opens a public plans page (`GET /api/plans/public`,
  anonymous, rate limited; shows the public plans, the tax and the text of `Plans:Contact`; the button is hidden where the host sells no
  plans). Inside, «اشتراک و پلن» is its own menu entry (people with `Membership.View`; our seller with `Plans.Manage` also gets the
  orders and invoices of every organization), no longer a tab of the security settings.
* **Requests from the plans page**: its buttons («درخواست خرید این پلن», «درخواست دوره‌ی آزمایشی») open a form (organization, contact,
  phone, optional e-mail / plan / note) that `POST /api/plans/public/leads` stores (anonymous, rate limited, validated, at most 500
  unhandled at once; table `Leads`). Our seller reads them in «اشتراک و پلن» (`GET admin/leads`, `POST admin/leads/{id}/handled`), creates
  the organization and gives it a plan or the trial. «اشتراک و پلن» sits in the sidebar under «حساب».
* **Not yet**: a real gateway, automatic (recurring) renewal.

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
