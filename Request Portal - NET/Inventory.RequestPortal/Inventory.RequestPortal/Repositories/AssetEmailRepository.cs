using Microsoft.Data.SqlClient;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.Repositories
{
    public class AssetEmailLogEntry
    {
        public int LogId { get; set; }
        public DateTime CreatedAt { get; set; }
        public string Portal { get; set; } = "RequestPortal";
        public int? AssetRequestId { get; set; }
        public string? RequestNumber { get; set; }
        public string EmailKind { get; set; } = string.Empty;
        public int? RecipientUserId { get; set; }
        public string? RecipientName { get; set; }
        public string? RecipientAddress { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Status { get; set; } = "Sent";   // Sent | Failed | Skipped
        public string? Detail { get; set; }
    }

    /// <summary>One person an email can go to, and where it would be sent.</summary>
    public class AssetEmailRecipient
    {
        public int UserId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Position { get; set; }
        public string? Department { get; set; }
        public string? Branch { get; set; }
        public string Roles { get; set; } = string.Empty;
        public string? Address { get; set; }
        /// <summary>Own (the employee's email), Branch (a shared branch mailbox) or None.</summary>
        public string Source { get; set; } = "None";
    }

    /// <summary>What one portal's emails did over a period, and how its most recent email ended.</summary>
    public class AssetEmailPortalHealth
    {
        public int Sent { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public string? LastStatus { get; set; }
        public string? LastDetail { get; set; }
        public DateTime? LastAt { get; set; }
    }

    /// <summary>The mail server settings saved on the SMTP settings page (one row in dbo.AssetEmailSmtp).</summary>
    public class AssetEmailSmtpRow
    {
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; } = 587;
        public bool EnableSsl { get; set; }
        public string FromAddress { get; set; } = string.Empty;
        public string? FromName { get; set; }
        public int TimeoutSeconds { get; set; } = 30;
        public DateTime UpdatedAt { get; set; }
        public int? UpdatedByUserId { get; set; }
        public string? UpdatedByName { get; set; }
    }

    public class AssetEmailLogSummary
    {
        public int Sent { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
    }

    public interface IAssetEmailRepository
    {
        /// <summary>False until Migration_AssetEmail_CreateTables.sql has run.</summary>
        Task<bool> IsReadyAsync();
        /// <summary>The switch an administrator set on the Email Notifications page. Null when nobody has set it.</summary>
        Task<bool?> GetEnabledSettingAsync();
        Task SetEnabledAsync(bool enabled, int userId);
        Task LogAsync(AssetEmailLogEntry entry);
        Task<(List<AssetEmailLogEntry> Rows, int Total)> GetLogAsync(string? status, string? search, int page, int pageSize);
        Task<AssetEmailLogSummary> GetSummaryAsync(int days);
        /// <summary>One portal's emails over the period, and how its most recent email ended.</summary>
        Task<AssetEmailPortalHealth> GetPortalHealthAsync(string portal, int days);
        /// <summary>True once Migration_AssetEmailSmtp_CreateTable.sql has run.</summary>
        Task<bool> IsSmtpTableReadyAsync();
        /// <summary>True once Migration_MailSendingPause_CreateTable.sql has run.</summary>
        Task<bool> IsMailPauseTableReadyAsync();
        /// <summary>True when the SMTP page has paused all outgoing mail. Fails closed: a database error counts as paused.</summary>
        Task<bool> IsMailPausedAsync();
        Task SetMailPausedAsync(bool paused, int userId);
        /// <summary>The settings saved on the SMTP settings page, or null when none are saved or the table is missing.</summary>
        Task<AssetEmailSmtpRow?> GetSmtpAsync();
        Task SaveSmtpAsync(AssetEmailSmtpRow row, int userId);
        /// <summary>Removes the saved settings, so the configuration file is used again.</summary>
        Task ClearSmtpAsync();
        /// <summary>Where an email to each of these users would go.</summary>
        Task<List<AssetEmailRecipient>> ResolveRecipientsAsync(IReadOnlyCollection<int> userIds);
        /// <summary>Everyone who can be emailed about an asset request, with where it would go. filter: all, branch or missing.</summary>
        Task<List<AssetEmailRecipient>> GetCoverageAsync(string filter);
    }

    public class AssetEmailRepository : IAssetEmailRepository
    {
        private static bool _ready;
        private static DateTime _readyCheckedAt = DateTime.MinValue;

        private readonly IConnectionStringProvider _conn;
        private readonly ILogger<AssetEmailRepository> _logger;

        public AssetEmailRepository(IConnectionStringProvider conn, ILogger<AssetEmailRepository> logger)
        {
            _conn = conn;
            _logger = logger;
        }

        private SqlConnection NewConnection() => new(_conn.GetConnectionString());

        public async Task<AssetEmailPortalHealth> GetPortalHealthAsync(string portal, int days)
        {
            var h = new AssetEmailPortalHealth();
            if (!await IsReadyAsync()) return h;
            using var con = NewConnection();
            await con.OpenAsync();

            using (var counts = new SqlCommand(@"
                SELECT Status, COUNT(*) FROM dbo.AssetEmailLog
                WHERE Portal = @Portal AND CreatedAt >= DATEADD(DAY, -@Days, SYSUTCDATETIME()) GROUP BY Status", con))
            {
                counts.Parameters.AddWithValue("@Portal", portal);
                counts.Parameters.AddWithValue("@Days", days);
                using var r = await counts.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    int n = r.GetInt32(1);
                    switch (r.GetString(0)) { case "Sent": h.Sent = n; break; case "Failed": h.Failed = n; break; case "Skipped": h.Skipped = n; break; }
                }
            }

            using (var last = new SqlCommand("SELECT TOP 1 Status, Detail, CreatedAt FROM dbo.AssetEmailLog WHERE Portal = @Portal ORDER BY LogId DESC", con))
            {
                last.Parameters.AddWithValue("@Portal", portal);
                using var r = await last.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    h.LastStatus = r.GetString(0);
                    h.LastDetail = r.IsDBNull(1) ? null : r.GetString(1);
                    h.LastAt = DateTime.SpecifyKind(r.GetDateTime(2), DateTimeKind.Utc);
                }
            }
            return h;
        }

        public async Task<bool> IsReadyAsync()
        {
            if (_ready) return true;
            if (DateTime.UtcNow - _readyCheckedAt < TimeSpan.FromSeconds(20)) return false;

            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                SELECT CASE WHEN OBJECT_ID('dbo.AssetEmailLog', 'U') IS NOT NULL
                             AND OBJECT_ID('dbo.AssetEmailSetting', 'U') IS NOT NULL THEN 1 ELSE 0 END", con);
            _ready = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
            _readyCheckedAt = DateTime.UtcNow;
            return _ready;
        }

        // ── SMTP settings saved on the page ──────────────────────────────────

        private static bool _smtpReady;
        private static DateTime _smtpReadyCheckedAt = DateTime.MinValue;

        public async Task<bool> IsMailPauseTableReadyAsync()
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID('dbo.MailSendingPause', 'U') IS NOT NULL THEN 1 ELSE 0 END", con);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        }

        public async Task<bool> IsMailPausedAsync()
        {
            // Not cached: a paused state must take effect on the next email, and a freshly run migration must be seen at once.
            try
            {
                using var con = NewConnection();
                await con.OpenAsync();
                using var cmd = new SqlCommand(@"
                    IF OBJECT_ID('dbo.MailSendingPause', 'U') IS NULL
                        SELECT CAST(0 AS BIT)
                    ELSE
                        SELECT TOP 1 IsPaused FROM dbo.MailSendingPause WHERE PauseId = 1", con);
                var result = await cmd.ExecuteScalarAsync();
                return result is bool paused && paused;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not read the mail pause switch. Mail is held until it can be read.");
                return true;
            }
        }

        public async Task SetMailPausedAsync(bool paused, int userId)
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                MERGE dbo.MailSendingPause AS t
                USING (SELECT 1 AS PauseId) AS s ON t.PauseId = s.PauseId
                WHEN MATCHED THEN
                    UPDATE SET IsPaused = @Paused, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @UserId
                WHEN NOT MATCHED THEN
                    INSERT (PauseId, IsPaused, UpdatedByUserId) VALUES (1, @Paused, @UserId);", con);
            cmd.Parameters.AddWithValue("@Paused", paused);
            cmd.Parameters.AddWithValue("@UserId", userId);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<bool> IsSmtpTableReadyAsync()
        {
            if (_smtpReady) return true;
            if (DateTime.UtcNow - _smtpReadyCheckedAt < TimeSpan.FromSeconds(20)) return false;

            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand("SELECT CASE WHEN OBJECT_ID('dbo.AssetEmailSmtp', 'U') IS NOT NULL THEN 1 ELSE 0 END", con);
            _smtpReady = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
            _smtpReadyCheckedAt = DateTime.UtcNow;
            return _smtpReady;
        }

        public async Task<AssetEmailSmtpRow?> GetSmtpAsync()
        {
            if (!await IsSmtpTableReadyAsync()) return null;
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                SELECT s.Host, s.Port, s.EnableSsl, s.FromAddress, s.FromName, s.TimeoutSeconds, s.UpdatedAt, s.UpdatedByUserId, u.Name
                FROM dbo.AssetEmailSmtp s
                LEFT JOIN dbo.[User] u ON u.UserId = s.UpdatedByUserId
                WHERE s.SmtpId = 1", con);
            using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;
            return new AssetEmailSmtpRow
            {
                Host = r.GetString(0),
                Port = r.GetInt32(1),
                EnableSsl = r.GetBoolean(2),
                FromAddress = r.GetString(3),
                FromName = r.IsDBNull(4) ? null : r.GetString(4),
                TimeoutSeconds = r.GetInt32(5),
                UpdatedAt = DateTime.SpecifyKind(r.GetDateTime(6), DateTimeKind.Utc),
                UpdatedByUserId = r.IsDBNull(7) ? null : r.GetInt32(7),
                UpdatedByName = r.IsDBNull(8) ? null : r.GetString(8)
            };
        }

        public async Task SaveSmtpAsync(AssetEmailSmtpRow row, int userId)
        {
            if (!await IsSmtpTableReadyAsync())
                throw new InvalidOperationException("Run Migration_AssetEmailSmtp_CreateTable.sql first. The SMTP settings are stored in the database.");
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                MERGE dbo.AssetEmailSmtp AS t
                USING (SELECT CAST(1 AS TINYINT) AS SmtpId) AS s ON t.SmtpId = s.SmtpId
                WHEN MATCHED THEN UPDATE SET Host = @Host, Port = @Port, EnableSsl = @Ssl, FromAddress = @From, FromName = @Name,
                                             TimeoutSeconds = @Timeout, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @User
                WHEN NOT MATCHED THEN INSERT (SmtpId, Host, Port, EnableSsl, FromAddress, FromName, TimeoutSeconds, UpdatedByUserId)
                                      VALUES (1, @Host, @Port, @Ssl, @From, @Name, @Timeout, @User);", con);
            cmd.Parameters.AddWithValue("@Host", Cut(row.Host, 255)!);
            cmd.Parameters.AddWithValue("@Port", row.Port);
            cmd.Parameters.AddWithValue("@Ssl", row.EnableSsl);
            cmd.Parameters.AddWithValue("@From", Cut(row.FromAddress, 255)!);
            cmd.Parameters.AddWithValue("@Name", (object?)Cut(row.FromName, 100) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Timeout", row.TimeoutSeconds);
            cmd.Parameters.AddWithValue("@User", userId);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task ClearSmtpAsync()
        {
            if (!await IsSmtpTableReadyAsync()) return;
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand("DELETE FROM dbo.AssetEmailSmtp WHERE SmtpId = 1", con);
            await cmd.ExecuteNonQueryAsync();
        }

        // ── Switch ───────────────────────────────────────────────────────────

        public async Task<bool?> GetEnabledSettingAsync()
        {
            try
            {
                if (!await IsReadyAsync()) return null;
                using var con = NewConnection();
                await con.OpenAsync();
                using var cmd = new SqlCommand("SELECT SettingValue FROM dbo.AssetEmailSetting WHERE SettingKey = 'Enabled'", con);
                var v = await cmd.ExecuteScalarAsync();
                if (v == null || v == DBNull.Value) return null;
                return string.Equals(Convert.ToString(v), "true", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "[AssetEmail] Could not read the on/off setting; using the configuration value.");
                return null;
            }
        }

        public async Task SetEnabledAsync(bool enabled, int userId)
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                MERGE dbo.AssetEmailSetting AS t
                USING (SELECT 'Enabled' AS SettingKey) AS s ON t.SettingKey = s.SettingKey
                WHEN MATCHED THEN UPDATE SET SettingValue = @V, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @U
                WHEN NOT MATCHED THEN INSERT (SettingKey, SettingValue, UpdatedByUserId) VALUES ('Enabled', @V, @U);", con);
            cmd.Parameters.AddWithValue("@V", enabled ? "true" : "false");
            cmd.Parameters.AddWithValue("@U", userId);
            await cmd.ExecuteNonQueryAsync();
        }

        // ── Log ──────────────────────────────────────────────────────────────

        private static string? Cut(string? s, int max) => string.IsNullOrEmpty(s) ? s : (s.Length <= max ? s : s.Substring(0, max));

        public async Task LogAsync(AssetEmailLogEntry e)
        {
            try
            {
                if (!await IsReadyAsync()) return;
                using var con = NewConnection();
                await con.OpenAsync();
                using var cmd = new SqlCommand(@"
                    INSERT INTO dbo.AssetEmailLog
                        (Portal, AssetRequestId, RequestNumber, EmailKind, RecipientUserId, RecipientName, RecipientAddress, Subject, Status, Detail)
                    VALUES (@Portal, @Req, @Num, @Kind, @User, @Name, @Addr, @Subject, @Status, @Detail)", con);
                cmd.Parameters.AddWithValue("@Portal", Cut(e.Portal, 20)!);
                cmd.Parameters.AddWithValue("@Req", (object?)(e.AssetRequestId > 0 ? e.AssetRequestId : null) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Num", (object?)Cut(e.RequestNumber, 30) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Kind", Cut(e.EmailKind, 30)!);
                cmd.Parameters.AddWithValue("@User", (object?)e.RecipientUserId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Name", (object?)Cut(e.RecipientName, 150) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Addr", (object?)Cut(e.RecipientAddress, 255) ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Subject", Cut(e.Subject, 300) ?? string.Empty);
                cmd.Parameters.AddWithValue("@Status", e.Status);
                cmd.Parameters.AddWithValue("@Detail", (object?)Cut(e.Detail, 500) ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                // The log is a convenience. It must never stop an email or an approval.
                _logger.LogWarning(ex, "[AssetEmail] Could not write the email log row.");
            }
        }

        public async Task<(List<AssetEmailLogEntry> Rows, int Total)> GetLogAsync(string? status, string? search, int page, int pageSize)
        {
            var rows = new List<AssetEmailLogEntry>();
            if (!await IsReadyAsync()) return (rows, 0);
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 25;

            string? like = string.IsNullOrWhiteSpace(search) ? null
                : "%" + search.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
            string? st = status is "Sent" or "Failed" or "Skipped" ? status : null;
            const string where = @" WHERE (@Status IS NULL OR Status = @Status)
                AND (@Like IS NULL OR RequestNumber LIKE @Like OR RecipientName LIKE @Like OR RecipientAddress LIKE @Like OR Subject LIKE @Like OR Detail LIKE @Like)";

            using var con = NewConnection();
            await con.OpenAsync();
            int total;
            using (var cnt = new SqlCommand("SELECT COUNT(*) FROM dbo.AssetEmailLog" + where, con))
            {
                cnt.Parameters.AddWithValue("@Status", (object?)st ?? DBNull.Value);
                cnt.Parameters.AddWithValue("@Like", (object?)like ?? DBNull.Value);
                total = Convert.ToInt32(await cnt.ExecuteScalarAsync());
            }

            using var cmd = new SqlCommand(@"
                SELECT LogId, CreatedAt, Portal, AssetRequestId, RequestNumber, EmailKind, RecipientUserId, RecipientName,
                       RecipientAddress, Subject, Status, Detail
                FROM dbo.AssetEmailLog" + where + @"
                ORDER BY LogId DESC OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY", con);
            cmd.Parameters.AddWithValue("@Status", (object?)st ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Like", (object?)like ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Skip", (page - 1) * pageSize);
            cmd.Parameters.AddWithValue("@Take", pageSize);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                rows.Add(new AssetEmailLogEntry
                {
                    LogId = r.GetInt32(0),
                    CreatedAt = DateTime.SpecifyKind(r.GetDateTime(1), DateTimeKind.Utc),
                    Portal = r.GetString(2),
                    AssetRequestId = r.IsDBNull(3) ? null : r.GetInt32(3),
                    RequestNumber = r.IsDBNull(4) ? null : r.GetString(4),
                    EmailKind = r.GetString(5),
                    RecipientUserId = r.IsDBNull(6) ? null : r.GetInt32(6),
                    RecipientName = r.IsDBNull(7) ? null : r.GetString(7),
                    RecipientAddress = r.IsDBNull(8) ? null : r.GetString(8),
                    Subject = r.GetString(9),
                    Status = r.GetString(10),
                    Detail = r.IsDBNull(11) ? null : r.GetString(11)
                });
            }
            return (rows, total);
        }

        public async Task<AssetEmailLogSummary> GetSummaryAsync(int days)
        {
            var s = new AssetEmailLogSummary();
            if (!await IsReadyAsync()) return s;
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                SELECT Status, COUNT(*) FROM dbo.AssetEmailLog
                WHERE CreatedAt >= DATEADD(DAY, -@Days, SYSUTCDATETIME()) GROUP BY Status", con);
            cmd.Parameters.AddWithValue("@Days", days);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                int n = r.GetInt32(1);
                switch (r.GetString(0)) { case "Sent": s.Sent = n; break; case "Failed": s.Failed = n; break; case "Skipped": s.Skipped = n; break; }
            }
            return s;
        }

        // ── Recipients ───────────────────────────────────────────────────────

        private const string AddressColumns = @"
            (SELECT TOP 1 ea.EmailAddress FROM dbo.EmployeeEmail ee JOIN dbo.EmailAddress ea ON ea.EmailId = ee.EmailId
             WHERE ee.EmpId = e.EmpId AND ee.IsActive = 1 AND ea.IsActive = 1 ORDER BY ee.IsPrimary DESC, ee.EmailId) AS OwnEmail,
            (SELECT ea2.EmailAddress FROM dbo.Branch bb JOIN dbo.EmailAddress ea2 ON ea2.EmailId = bb.EmailId
             WHERE bb.BranchId = e.BranchId AND ea2.IsActive = 1) AS BranchEmail";

        private static AssetEmailRecipient Read(SqlDataReader r, bool withRoles)
        {
            var rec = new AssetEmailRecipient
            {
                UserId = r.GetInt32(0),
                Name = r.IsDBNull(1) ? string.Empty : r.GetString(1)
            };
            int i = 2;
            if (withRoles)
            {
                rec.Position = r.IsDBNull(i) ? null : r.GetString(i); i++;
                rec.Department = r.IsDBNull(i) ? null : r.GetString(i); i++;
                rec.Branch = r.IsDBNull(i) ? null : r.GetString(i); i++;
                rec.Roles = r.IsDBNull(i) ? string.Empty : r.GetString(i).Trim().TrimEnd(';').Trim(); i++;
            }
            string? own = r.IsDBNull(i) ? null : r.GetString(i).Trim(); i++;
            string? branch = r.IsDBNull(i) ? null : r.GetString(i).Trim();
            if (!string.IsNullOrEmpty(own)) { rec.Address = own; rec.Source = "Own"; }
            else if (!string.IsNullOrEmpty(branch)) { rec.Address = branch; rec.Source = "Branch"; }
            return rec;
        }

        public async Task<List<AssetEmailRecipient>> ResolveRecipientsAsync(IReadOnlyCollection<int> userIds)
        {
            var list = new List<AssetEmailRecipient>();
            var ids = userIds.Distinct().ToList();
            if (ids.Count == 0) return list;

            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand { Connection = con };
            var names = new List<string>();
            for (int i = 0; i < ids.Count; i++) { names.Add("@u" + i); cmd.Parameters.AddWithValue("@u" + i, ids[i]); }
            cmd.CommandText = $@"
                SELECT u.UserId, e.Name, {AddressColumns}
                FROM dbo.[User] u
                JOIN dbo.Employee e ON e.EmpId = u.EmpId
                WHERE u.UserId IN ({string.Join(",", names)})";
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(Read(r, withRoles: false));
            return list;
        }

        public async Task<List<AssetEmailRecipient>> GetCoverageAsync(string filter)
        {
            var list = new List<AssetEmailRecipient>();
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand($@"
                SELECT TOP 1500 u.UserId, e.Name, e.Position, d.Name, b.Name,
                       LTRIM(RTRIM(
                           CASE WHEN art.ApprovalRole IS NOT NULL THEN art.ApprovalRole + ' approver; ' ELSE '' END
                         + CASE WHEN d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %' THEN 'IT staff; ' ELSE '' END
                         + CASE WHEN EXISTS (SELECT 1 FROM dbo.AssetApprover a WHERE a.ApprovalRole = 'Comptroller' AND a.EmpId = e.EmpId) THEN 'Comptroller; ' ELSE '' END)) AS Roles,
                       {AddressColumns}
                FROM dbo.[User] u
                JOIN dbo.Employee e ON e.EmpId = u.EmpId
                LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
                LEFT JOIN dbo.Branch b ON b.BranchId = e.BranchId
                OUTER APPLY (SELECT TOP 1 x.ApprovalRole FROM dbo.ApprovalRoleTitle x
                             WHERE x.IsActive = 1 AND UPPER(LTRIM(RTRIM(x.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position)))) art
                WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                  AND u.UserId = (SELECT MIN(u2.UserId) FROM dbo.[User] u2 WHERE u2.EmpId = e.EmpId AND ISNULL(u2.IsActive, 1) = 1)
                  AND (art.ApprovalRole IS NOT NULL
                       OR d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %'
                       OR EXISTS (SELECT 1 FROM dbo.AssetApprover a WHERE a.ApprovalRole = 'Comptroller' AND a.EmpId = e.EmpId))
                ORDER BY e.Name", con);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(Read(r, withRoles: true));

            return filter switch
            {
                "missing" => list.Where(x => x.Source == "None").ToList(),
                "branch" => list.Where(x => x.Source == "Branch").ToList(),
                _ => list
            };
        }
    }
}

