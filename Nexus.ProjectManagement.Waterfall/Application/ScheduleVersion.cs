using System.Security.Cryptography;
using System.Text;
using Nexus.ProjectManagement.Waterfall.Domain;

namespace Nexus.ProjectManagement.Waterfall.Application;

/// <summary>
/// A short fingerprint of what a schedule change set can change: each activity's structure and plan figures, and the links between
/// them. A save carries the fingerprint of the schedule it was made on; when the schedule no longer has that fingerprint (someone saved
/// or imported in the meantime) the save is refused instead of overwriting. Progress reported on activities is not part of it, so
/// reporting progress never makes an open schedule stale.
/// </summary>
public static class ScheduleVersion
{
    public static string Of(IEnumerable<Activity> activities, IEnumerable<ActivityDependency> dependencies)
    {
        var text = new StringBuilder();
        foreach (var a in activities.OrderBy(a => a.Id))
        {
            text.Append(a.Id).Append('|').Append(a.ParentActivityId).Append('|').Append(a.Name).Append('|').Append(a.Description).Append('|')
                .Append(a.ResponsibleUserId).Append('|').Append(a.ApproverUserId).Append('|').Append(a.StartDate).Append('|').Append(a.EndDate).Append('|')
                .Append(a.DurationDays).Append('|').Append(a.ManHours).Append('|').Append(a.Weight).Append('|').Append(a.IsMilestone).Append('|')
                .Append(a.Cost).Append('|').Append((int)a.Importance).Append('|').Append((int)a.Complexity).Append('|').Append(a.Position).Append('\n');
        }

        text.Append('#');
        foreach (var d in dependencies.OrderBy(d => d.Id))
        {
            text.Append(d.Id).Append('|').Append(d.PredecessorActivityId).Append('|').Append(d.SuccessorActivityId).Append('|')
                .Append((int)d.Type).Append('|').Append(d.LagDays).Append('\n');
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..32].ToLowerInvariant();
    }
}
