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

/// <summary>Asks the access policy on behalf of the contract services; does nothing while the rule is off.</summary>
public sealed class ContractAccessGuard(IContractRepository repository, IContractAccessPolicy? policy = null, ContractsOptions? options = null)
{
    public static readonly Error Denied = Error.Forbidden("دسترسی شما به این بخش از پروژه در تنظیمات پروژه محدود شده است.");

    private bool Active => options?.EnforceAccessMatrix == true && policy is not null;

    /// <summary>Whether the user may see the area of a project; true while the rule is off.</summary>
    public async Task<bool> CanViewAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        !Active || await policy!.CanViewAsync(projectId, area, cancellationToken);

    /// <summary>Null when the user may see the area of the project (or the rule is off), else <see cref="Denied"/>.</summary>
    public async Task<Error?> CheckViewAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        await CanViewAsync(projectId, area, cancellationToken) ? null : Denied;

    /// <summary>Null when the user may change the area of the project (or the rule is off), else <see cref="Denied"/>.</summary>
    public async Task<Error?> CheckManageAsync(Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        !Active || await policy!.CanManageAsync(projectId, area, cancellationToken) ? null : Denied;

    /// <summary>Like <see cref="CheckViewAsync"/>, for the project of a contract. A contract that does not exist passes: the service answers "not found" itself.</summary>
    public async Task<Error?> CheckViewOfContractAsync(Guid contractId, ContractAccessArea area, CancellationToken cancellationToken)
    {
        if (!Active)
        {
            return null;
        }

        var contract = await repository.GetContractAsync(contractId, cancellationToken);
        return contract is null ? null : await CheckViewAsync(contract.ProjectId, area, cancellationToken);
    }

    /// <summary>Like <see cref="CheckManageAsync"/>, for the project of a contract (a missing contract passes, as above).</summary>
    public async Task<Error?> CheckManageOfContractAsync(Guid contractId, ContractAccessArea area, CancellationToken cancellationToken)
    {
        if (!Active)
        {
            return null;
        }

        var contract = await repository.GetContractAsync(contractId, cancellationToken);
        return contract is null ? null : await CheckManageAsync(contract.ProjectId, area, cancellationToken);
    }
}

/// <summary>Lets a service hold the guard as optional: no guard means no rule.</summary>
public static class ContractAccessGuardExtensions
{
    public static Task<Error?> ViewAsync(this ContractAccessGuard? guard, Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckViewAsync(projectId, area, cancellationToken);

    public static Task<Error?> ManageAsync(this ContractAccessGuard? guard, Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckManageAsync(projectId, area, cancellationToken);

    public static Task<Error?> ViewOfContractAsync(this ContractAccessGuard? guard, Guid contractId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckViewOfContractAsync(contractId, area, cancellationToken);

    public static Task<Error?> ManageOfContractAsync(this ContractAccessGuard? guard, Guid contractId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null ? Task.FromResult<Error?>(null) : guard.CheckManageOfContractAsync(contractId, area, cancellationToken);

    public static async Task<bool> MayViewAsync(this ContractAccessGuard? guard, Guid projectId, ContractAccessArea area, CancellationToken cancellationToken) =>
        guard is null || await guard.CanViewAsync(projectId, area, cancellationToken);
}
