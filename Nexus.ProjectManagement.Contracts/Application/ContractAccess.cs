using Nexus.ProjectManagement.Contracts.Permissions;
using NexusCore.Application.Identity.Permissions;
using NexusCore.SharedKernel.Results;

namespace Nexus.ProjectManagement.Contracts.Application;

/// <summary>The two parts of a project's money records that are governed separately: contracts (with their addenda) and invoices.</summary>
public enum ContractAccessArea
{
    Contract,
    Invoice
}

/// <summary>
/// Optional: whether the signed-in user may see or manage a project's contracts or invoices. The module owns no such rule (it only
/// asks); an integration that knows the project's access settings registers it. With none registered, or with
/// <see cref="ContractsOptions.EnforceAccessMatrix"/> off (the default), every request is as open as it always was.
/// With no signed-in user (a background job) the implementation should allow.
/// </summary>
public interface IContractAccessPolicy
{
    Task<bool> CanViewAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken);

    Task<bool> CanManageAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken);
}

/// <summary>Opt-in behaviour of the Contracts module. Every switch defaults to off, so a host that already uses the module sees exactly what it always saw.</summary>
public sealed class ContractsOptions
{
    /// <summary>When on (and an <see cref="IContractAccessPolicy"/> is registered), listing, reading and changing contracts, addenda and
    /// invoices is limited to who the project's access settings allow. Off (the default) leaves access to the permissions alone, as before.</summary>
    public bool EnforceAccessMatrix { get; set; }

    /// <summary>Off by default. When on, an invoice (made, changed or sent for approval) may not take the total invoiced above the contract's
    /// current amount times the project's actual progress.</summary>
    public bool EnforceProgressLimit { get; set; }
}

/// <summary>
/// The one place the contract services ask "may this user see / change this part of the project?". It has two modes:
/// <list type="bullet">
/// <item>Project roles (the host activated <see cref="PermissionScope.Project"/>): the answer is the project-scoped permission the
/// operation needs (<paramref name="permissions"/>). The old access matrix stands down - project roles replace it, and keeping both
/// would make two answers to one question. Invoices keep their own view permission (<see cref="ContractPermissions.ViewInvoices"/>),
/// so "may see the contracts but not the invoices" is still possible, as the matrix allowed.</item>
/// <item>Otherwise the old behaviour, unchanged: the access matrix when <see cref="ContractsOptions.EnforceAccessMatrix"/> is on and a
/// policy is registered, else open (the endpoint's global permission already decided).</item>
/// </list>
/// </summary>
public sealed class ContractAccessGuard(
    IContractRepository repository,
    IContractAccessPolicy? policy = null,
    ContractsOptions? options = null,
    IScopedPermissionAuthorizer? permissions = null,
    ActivePermissionScopes? scopes = null)
{
    public static readonly Error Denied = Error.Forbidden("دسترسی شما به این بخش از پروژه در تنظیمات پروژه محدود شده است.");

    private bool ProjectRoles => scopes?.IsActive(PermissionScope.Project) == true;

    private bool MatrixActive => !ProjectRoles && options?.EnforceAccessMatrix == true && policy is not null;

    private static string ViewPermission(ContractAccessArea area) =>
        area == ContractAccessArea.Invoice ? ContractPermissions.ViewInvoices : ContractPermissions.View;

    /// <summary>Whether the user may see the area of a project.</summary>
    public async Task<bool> CanViewAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        await CheckViewAsync(projectId, area, cancellationToken) is null;

    /// <summary>Null when the user may see the area of the project, else the reason.</summary>
    public async Task<Error?> CheckViewAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken)
    {
        if (ProjectRoles)
        {
            return await permissions.RequireAsync(PermissionScope.Project, projectId, ViewPermission(area), cancellationToken);
        }

        return !MatrixActive || await policy!.CanViewAsync(projectId, area, cancellationToken) ? null : Denied;
    }

    /// <summary>Null when the user may do the operation that needs <paramref name="permission"/> on the area of the project, else the reason.</summary>
    public async Task<Error?> CheckManageAsync(Guid projectId, ContractAccessArea area, string permission, CancellationToken cancellationToken)
    {
        if (ProjectRoles)
        {
            return await permissions.RequireAsync(PermissionScope.Project, projectId, permission, cancellationToken);
        }

        return !MatrixActive || await policy!.CanManageAsync(projectId, area, cancellationToken) ? null : Denied;
    }

    /// <summary>Like <see cref="CheckViewAsync"/>, for the project of a contract. A contract that does not exist passes: the service
    /// answers "not found" itself and does nothing, so nothing is shown or changed.</summary>
    public async Task<Error?> CheckViewOfContractAsync(Guid contractId, ContractAccessArea area, CancellationToken cancellationToken)
    {
        if (!ProjectRoles && !MatrixActive)
        {
            return null;
        }

        var contract = await repository.GetContractAsync(contractId, cancellationToken);
        return contract is null ? null : await CheckViewAsync(contract.ProjectId, area, cancellationToken);
    }

    /// <summary>Like <see cref="CheckManageAsync"/>, for the project of a contract (a missing contract passes, as above).</summary>
    public async Task<Error?> CheckManageOfContractAsync(Guid contractId, ContractAccessArea area, string permission, CancellationToken cancellationToken)
    {
        if (!ProjectRoles && !MatrixActive)
        {
            return null;
        }

        var contract = await repository.GetContractAsync(contractId, cancellationToken);
        return contract is null ? null : await CheckManageAsync(contract.ProjectId, area, permission, cancellationToken);
    }
}

/// <summary>Lets a service hold the guard as optional: no guard means no rule.</summary>
public static class ContractAccessGuardExtensions
{
    public static Task<Error?> ViewAsync(this ContractAccessGuard? guard, Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckViewAsync(projectId, area, cancellationToken);

    public static Task<Error?> ManageAsync(this ContractAccessGuard? guard, Guid projectId, ContractAccessArea area, string permission, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckManageAsync(projectId, area, permission, cancellationToken);

    public static Task<Error?> ViewOfContractAsync(this ContractAccessGuard? guard, Guid contractId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckViewOfContractAsync(contractId, area, cancellationToken);

    public static Task<Error?> ManageOfContractAsync(this ContractAccessGuard? guard, Guid contractId, ContractAccessArea area, string permission, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckManageOfContractAsync(contractId, area, permission, cancellationToken);

    public static async Task<bool> MayViewAsync(this ContractAccessGuard? guard, Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null || await guard.CanViewAsync(projectId, area, cancellationToken);
}
