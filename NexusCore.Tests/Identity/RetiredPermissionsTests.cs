using NexusCore.Application.Identity.Options;
using NexusCore.Domain.Identity;

namespace NexusCore.Tests.Identity;

public sealed class RetiredPermissionsTests
{
    private static Permission Of(string name, string module = "TaskManagement") => new(Guid.NewGuid(), name, module, "x");

    [Theory]
    [InlineData("Requests.Submit")]
    [InlineData("Requests.Handle")]
    [InlineData("Requests.Manage")]
    public void ThePermissionsOfTheRemovedRequestsAreNeverListedOrAssigned_EvenWithoutNarrowing(string name)
    {
        Assert.False(new ManagedPermissionOptions().IsManaged(Of(name)));
        Assert.False(new ManagedPermissionOptions { ManagedPermissionModules = ["TaskManagement"] }.IsManaged(Of(name)));
    }

    [Fact]
    public void OtherPermissionsAreUnaffected()
    {
        Assert.True(new ManagedPermissionOptions().IsManaged(Of("Tasks.View")));
        Assert.True(new ManagedPermissionOptions { ManagedPermissionModules = ["TaskManagement"] }.IsManaged(Of("Tasks.View")));
        Assert.False(new ManagedPermissionOptions { ManagedPermissionModules = ["Identity"] }.IsManaged(Of("Tasks.View")));
    }
}
