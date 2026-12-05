using System.Reflection;
using Nexus.ProjectManagement.Core.Application;

namespace Nexus.CompositionTests;

/// <summary>
/// Saving the charter and sending it for approval take the project's turn, so the two cannot interleave: a save read before the charter
/// was sent cannot be written after it, and two sends cannot start two approvals.
/// </summary>
public sealed class ProjectCharterLockTests(ProjectRolesDisabledHost host) : IClassFixture<ProjectRolesDisabledHost>
{
    [Fact]
    public async Task OneProjectsTurn_IsExclusive_AnotherProjectIsNotBlocked_AndReleasingLetsTheNextIn()
    {
        var gate = new InProcessProjectCharterLock();
        var one = Guid.NewGuid();

        await using (var turn = await gate.EnterAsync(one, default))
        {
            Assert.NotNull(turn);
            Assert.Null(await InProcessProjectCharterLock.TakeAsync(one, TimeSpan.FromMilliseconds(80), default));     // the same project waits (and here gives up)
            await using var other = await gate.EnterAsync(Guid.NewGuid(), default);                                  // another project is free
            Assert.NotNull(other);
        }

        await using var next = await InProcessProjectCharterLock.TakeAsync(one, TimeSpan.FromSeconds(2), default);    // released: the next one comes in
        Assert.NotNull(next);
    }

    [Fact]
    public async Task EightAtOnce_RunOneAfterAnother_NeverTogether()
    {
        var project = Guid.NewGuid();
        var inside = 0;
        var most = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
        {
            await using var turn = await InProcessProjectCharterLock.TakeAsync(project, TimeSpan.FromSeconds(10), default);
            Assert.NotNull(turn);
            most = Math.Max(most, Interlocked.Increment(ref inside));
            await Task.Delay(15);
            Interlocked.Decrement(ref inside);
        }));

        Assert.Equal(1, most);
    }

    [Theory]
    [InlineData("PUT", "/api/project-management/projects/{id:guid}")]
    [InlineData("POST", "/api/project-management/projects/{id:guid}/submit-for-approval")]
    public void TheSaveAndSendRoutes_TakeTheProjectsTurn(string method, string pattern)
    {
        var endpoint = host.Endpoints().Single(e => e.RoutePattern.RawText == pattern
            && e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()!.HttpMethods.Contains(method));
        var handler = endpoint.Metadata.GetMetadata<MethodInfo>()!;

        Assert.Contains(handler.GetParameters(), parameter => parameter.ParameterType == typeof(IProjectCharterLock));
    }
}
