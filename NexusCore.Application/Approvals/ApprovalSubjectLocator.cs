namespace NexusCore.Application.Approvals;

/// <summary>Which project a thing under approval belongs to, and the project-scoped permission that lets a person look at that kind of thing.</summary>
public sealed record ApprovalSubjectLocation(Guid ProjectId, string? ViewPermission);

/// <summary>
/// Implemented by the module that owns a kind of approvable thing (a risk, a document ...). It lets a read-only screen of an approval
/// check that the thing really belongs to the project it is asked under, and which permission guards looking at it, without that
/// screen knowing any module. A kind nobody locates cannot be shown (the safe answer).
/// </summary>
public interface IApprovalSubjectLocator
{
    bool Handles(string subjectType);

    Task<ApprovalSubjectLocation?> LocateAsync(string subjectType, Guid subjectId, CancellationToken cancellationToken);
}
