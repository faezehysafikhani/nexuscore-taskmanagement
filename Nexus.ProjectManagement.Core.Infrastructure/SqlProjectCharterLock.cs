using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Nexus.ProjectManagement.Core.Application;

namespace Nexus.ProjectManagement.Core.Infrastructure;

/// <summary>
/// On SQL Server: the project's turn is an exclusive application lock (sp_getapplock) held on a connection of its own for the length of
/// the change, so it covers every server of the product and never takes part in the change's own transaction. Other databases (the
/// tests): the in-process lock.
/// </summary>
public sealed class SqlProjectCharterLock(ProjectManagementCoreDbContext dbContext) : IProjectCharterLock
{
    public async Task<IAsyncDisposable?> EnterAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsSqlServer() || dbContext.Database.GetConnectionString() is not { } connectionString)
        {
            return await InProcessProjectCharterLock.TakeAsync(projectId, InProcessProjectCharterLock.Wait, cancellationToken);
        }

        var resource = $"project-charter:{projectId:N}";
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = connection.CreateCommand();
            command.CommandText = "DECLARE @result int; EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = @wait; SELECT @result;";
            command.Parameters.AddWithValue("@resource", resource);
            command.Parameters.AddWithValue("@wait", (int)InProcessProjectCharterLock.Wait.TotalMilliseconds);
            var granted = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            if (granted >= 0)
            {
                return new Turn(connection, resource);
            }
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }

        await connection.DisposeAsync();
        return null;
    }

    private sealed class Turn(SqlConnection connection, string resource) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';";
                command.Parameters.AddWithValue("@resource", resource);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // Closing the connection ends the session, which releases the lock anyway.
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}
