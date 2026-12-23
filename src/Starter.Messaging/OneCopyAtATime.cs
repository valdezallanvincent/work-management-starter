using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Starter.Messaging;

/// <summary>For background work that all copies of the application would otherwise do at the same time.</summary>
public static class OneCopyAtATime
{
    /// <summary>
    /// Runs the work, unless another copy is busy with work of this name. Then it returns false right away.
    /// The lock is in the database that the copies share. SQL Server ends it together with the connection, so a
    /// copy that crashes does not keep the others from working.
    /// </summary>
    public static async Task<bool> TryRunAloneAsync(this DbContext db, string name, Func<Task> work, CancellationToken cancellationToken)
    {
        // The lock belongs to the connection, so the connection has to stay open until the work is done.
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var result = await db.Database
                .SqlQuery<int>($"DECLARE @result int; EXEC @result = sp_getapplock @Resource = {name}, @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 0; SELECT @result AS Value;")
                .ToListAsync(cancellationToken);
            if (result[0] < 0)
            {
                return false;
            }

            try
            {
                await work();
                return true;
            }
            finally
            {
                await ReleaseAsync(db, name);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task ReleaseAsync(DbContext db, string name)
    {
        try
        {
            // Closing is not enough, because the connection goes back to a pool and stays open there.
            await db.Database.ExecuteSqlAsync($"EXEC sp_releaseapplock @Resource = {name}, @LockOwner = 'Session'", CancellationToken.None);
        }
        catch (SqlException)
        {
            // The connection was lost during the work, and the lock with it.
        }
    }
}
