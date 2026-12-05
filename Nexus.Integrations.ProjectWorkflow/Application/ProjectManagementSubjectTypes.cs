namespace Nexus.Integrations.ProjectWorkflow.Application;

/// <summary>
/// The SubjectType strings the ProjectManagement family submits as ApprovalSubject.SubjectType.
/// Workflow itself treats SubjectType as an opaque string and knows nothing about this list -
/// it exists here, in the integration layer, purely so a Project-specific override can be
/// validated against a real, known set of PM subject types and so admin UIs have something to
/// list without hardcoding it themselves.
/// </summary>
public static class ProjectManagementSubjectTypes
{
    public const string Project = "Project";
    public const string WaterfallActivity = "WaterfallActivity";
    public const string AgileTask = "AgileTask";
    public const string Risk = "Risk";
    public const string Stakeholder = "Stakeholder";
    public const string ProgressUpdate = "ProgressUpdate";
    public const string DelayReason = "DelayReason";
    public const string ProjectDocument = "ProjectDocument";
    public const string Action = "Action";
    public const string Contract = "Contract";
    public const string ContractAddendum = "ContractAddendum";
    public const string ContractInvoice = "ContractInvoice";
    public const string ActivityProgress = "ActivityProgress";
    public const string AgileTaskStatus = "AgileTaskStatus";
    public const string ActionStatus = "ActionStatus";
    public const string RiskResponseStatus = "RiskResponseStatus";

    /// <summary>One saved change set of a waterfall project's schedule (all of its added, changed and removed activities approved as a unit).</summary>
    public const string ProjectSchedule = "ProjectSchedule";

    public static IReadOnlyList<string> All { get; } =
        [Project, WaterfallActivity, AgileTask, Risk, Stakeholder, ProgressUpdate, DelayReason, ProjectDocument, Action, Contract, ContractAddendum, ContractInvoice,
         ActivityProgress, AgileTaskStatus, ActionStatus, RiskResponseStatus, ProjectSchedule];
}
