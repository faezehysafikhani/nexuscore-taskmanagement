# The project charter's approval: how it runs, how it is locked

Checked end to end on a real database (SQL Server) with separate users - the submitter, the project manager, the owner, an unrelated
user - with `Features:ProjectAccess:Enabled` both off and on. What each part does today, and the one thing this change added.

## The chain

* **Where the steps come from.** `ProjectWorkflowGroups` group `charter` (subject type `Project`). A project's own chain
  (`ScopeType=Project`, `ScopeId=<project>`) wins over the general chain; with neither, the charter needs no approval. An own chain with no
  steps means "no approval needed in this project" (the settings screen's checkbox with an empty list). Saving a chain refuses a step with no
  title, with neither or both of "user" and "role key", or with an unknown key.
* **Order.** Steps are numbered in the saved order (the list position); the title decides nothing (a first step titled "final approval" does not
  end the flow). `WorkflowInstance.Decide` moves `CurrentStepOrder` up by one and finishes only after the last step.
* **People.** A step names a role (`Manager`, `Owner`, the submitter's manager in the chart ...) or a user. The role is resolved to a real user
  when the approval starts (`ProjectApprovalParticipantResolver`) and stored with the steps (`StepsSnapshot`): editing the chain, or the
  project's manager, later does not move an approval already running; the next one uses the new chain. A required role nobody holds refuses the
  submission. (An owner step falls back to the manager when the project has no owner - `ApprovalParticipants.FallbackOf`.)
* **Inbox.** `GET /api/workflow/approval-center/` lists the instances whose current step is the caller's (or a substitute's). Step 2 appears
  only after step 1 is decided. Deciding is refused unless the caller is the step's approver, their substitute, or holds `Workflow.Configure`
  (`RequireDesignatedApprover`, on in the platform bundle); the submitter never decides their own charter.
* **Decisions.** Approve moves to the next step or approves the charter (`ApprovalGranted` -> `Project.Approve()`); reject ends the run
  (`ApprovalRejected` -> `Project.Reject()`), later steps never wake; the reason is kept. A rejected charter can be edited and sent again: a new
  run starts, the old one stays as history. Two decisions on one step at once: the first wins (`RowVersion`), the other gets a conflict.

## The lock

* A charter with the approvers (`PendingApproval`) is refused by `ProjectService.UpdateAsync` (409 `project.pending_approval`) for everyone,
  administrators included, until the approval ends; sending it again is refused (`project.already_pending`). The screen reads the state from the
  backend, so it holds after a refresh: the fields are read-only, save and send are hidden, print/PDF and the other tabs stay.
* **What this change added: the project's turn** (`IProjectCharterLock`, used by `PUT /projects/{id}` and `POST /projects/{id}/submit-for-approval`).
  Before it, the check and the write of a save, and the check and the start of a send, were not one step: eight sends at the same moment
  started up to eight approvals, and a save read before the send could be written after it. Now the two take a per-project turn (SQL Server:
  `sp_getapplock` on a connection of its own, so it covers every server; tests: in-process). The second one sees what the first left: a second
  send gets 409 `already_pending`, a save after a send gets 409 `pending_approval`.
