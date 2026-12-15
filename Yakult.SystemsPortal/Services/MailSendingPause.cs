using Microsoft.Data.SqlClient;

namespace Yakult.SystemsPortal.Services;

/// <summary>
/// Reads and sets the mail pause switch (dbo.MailSendingPause). It lives in the database this portal
/// is connected to, so the two portals share one switch only when they connect to the same database.
/// </summary>
public interface IMailSendingPause
{
    /// <summary>True while mail is paused. Fails closed: a database error counts as paused.</summary>
    Task<bool> IsPausedAsync();

    /// <summary>True once Migration_MailSendingPause_CreateTable.sql has run on this portal's database.</summary>
    Task<bool> IsTableReadyAsync();

    Task SetPausedAsync(bool paused, int? userId);
}

public sealed class MailSendingPause(IConnectionStringProvider connections, ILogger<MailSendingPause> logger) : IMailSendingPause
{
    public async Task<bool> IsPausedAsync()
    {
        try
        {
            await using var con = new SqlConnection(connections.GetConnectionString());
            await con.OpenAsync();
            await using var cmd = new SqlCommand(@"
                IF OBJECT_ID('dbo.MailSendingPause', 'U') IS NULL
                    SELECT CAST(0 AS BIT)
                ELSE
                    SELECT TOP 1 IsPaused FROM dbo.MailSendingPause WHERE PauseId = 1", con);
            var result = await cmd.ExecuteScalarAsync();
            return result is bool paused && paused;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Could not read the mail pause switch. Mail is held until it can be read.");
            return true;
        }
    }

    public async Task<bool> IsTableReadyAsync()
    {
        await using var con = new SqlConnection(connections.GetConnectionString());
        await con.OpenAsync();
        await using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID('dbo.MailSendingPause', 'U') IS NOT NULL THEN 1 ELSE 0 END", con);
        return Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
    }

    public async Task SetPausedAsync(bool paused, int? userId)
    {
        await using var con = new SqlConnection(connections.GetConnectionString());
        await con.OpenAsync();
        await using var cmd = new SqlCommand(@"
            MERGE dbo.MailSendingPause AS t
            USING (SELECT 1 AS PauseId) AS s ON t.PauseId = s.PauseId
            WHEN MATCHED THEN
                UPDATE SET IsPaused = @Paused, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @UserId
            WHEN NOT MATCHED THEN
                INSERT (PauseId, IsPaused, UpdatedByUserId) VALUES (1, @Paused, @UserId);", con);
        cmd.Parameters.AddWithValue("@Paused", paused);
        cmd.Parameters.AddWithValue("@UserId", (object?)userId ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync();
    }
}
