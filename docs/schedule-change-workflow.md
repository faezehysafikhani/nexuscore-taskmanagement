# Schedule changes: one save, one approval

How edits to a waterfall project's schedule travel from the browser to the stored plan.

## The flow

1. The schedule tab reads the editing plan (`GET /api/project-management/waterfall/schedule/plan`): activities, links, the calculated
   schedule, **`version`** (a hash of the structure, progress excluded), **`pending`** / **`lastUnapplied`** (the lock and the last refused
   proposal), the work calendar (`workingDaysFrom` + `workingDays`, one `1`/`0` per day), `rollUpSummaryWeights`, `projectStartDate`.
2. Every edit is made on a **working copy in the browser** (`services/schedule/scheduleWorkingCopy.ts`) and recalculated there with a port of
   the backend's calculator (`scheduleCalculator.ts`; parity tests compare it with the server on fixtures the backend produces:
   `ScheduleParityFixtureTests` writes them when `WRITE_SCHEDULE_FIXTURES=<file>` is set). Nothing is sent: no autosave, no request on blur,
   focus or tab change.
3. The toolbar's save sends **one** request: `POST .../schedule/changes` with `baseVersion`, the changed fields per activity (new ones carry
   a temporary `clientId`), the deleted ids and the new predecessor of each changed successor. A value set back to its original is not a
   change; an activity added and removed again is never sent; nothing changed means no request.
4. `ScheduleChangeService` checks the whole set (permissions per kind of change, project ownership of every id, unique client ids, parents,
   cycles, link rules, field ranges, responsible people, that the schedule still calculates, `baseVersion` = current version, nothing
   pending) and normalises it to real differences.
5. By the project's real stored workflow settings for the **`schedule`** group (`ProjectSchedule` subject):
   * no chain (or none configured): applied at once in one transaction, an `Applied` `ScheduleRevision` is recorded;
   * a chain: a `Pending` `ScheduleRevision` is stored with the change set, the approval starts, the plan is **not touched**.
6. Approval is the shared Workflow engine (sequential steps, delegation, history). The whole set is decided as one unit. On
   `ApprovalGranted` the revision is applied atomically (internal path: the submitter's permission is not re-checked; if the stored plan
   moved on, nothing is applied and the revision is marked `Failed`). On `ApprovalRejected` the revision is `Rejected` with the reason; the
   approved plan stays; the proposal can be read (`GET .../schedule/revisions/{id}`) and restored into the working copy.

## The lock

While a `Pending` revision exists every structural path answers `409 schedule.pending_approval`: batch save, activity create/update/delete,
dependency changes, apply calculated schedule, MS Project import, settings. Reporting actual progress (`WaterfallProgress.Submit`) is not
a structural change and stays open; it never rewrites a pending proposal (progress is not part of the version or the change set). The
lock is read from the database, so it holds across refresh, re-login, tabs and stale pages. It does not touch the charter or other tabs.

## Permissions

`Edit` for any save, plus `Create` (new activities), `Delete` (removals) and `ManageSchedule` (links); all project-scoped. A responsible
person must be the owner, the manager or a team member (400 otherwise, when project access is on). No permission was added to the
Project Manager / Project Team role templates.

## Schema

`waterfall.ScheduleRevisions` (+ index `IX_ScheduleRevisions_ProjectId_Status`): model configuration, `WaterfallScheduleRevisionSchemaUpgrade`,
`docs/upgrade/2026-12-05-add-schedule-revisions.sql`, and a test that the three agree.
