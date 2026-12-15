using Microsoft.Data.SqlClient;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Services;

namespace Yakult.SystemsPortal.Repositories;

/// <summary>
/// Requester-side storage for asset requests (New Item and Replacement). Requests are written to
/// dbo.AssetRequest / dbo.AssetRequestItem. A request first waits for the requester's department Supervisor
/// (status PendingSupervisor), or starts at PendingManager (a Supervisor or Manager requester, or a department with no
/// Supervisor) or PendingIT (a Manager requester with no Supervisor to ask). Manager approval, IT review and Comptroller
/// approval then happen in the Request Portal against the same tables.
/// </summary>
public interface IAssetRequestRepository
{
    /// <summary>False until Migration_AssetRequest_AllowAdRequester.sql has run. Requests from AD accounts need it.</summary>
    Task<bool> SupportsAdRequestersAsync();

    Task<AssetRequester?> GetEmployeeAsync(int employeeId);
    Task<List<AssetCategoryOption>> GetCategoriesAsync();
    Task<List<AssetSearchResult>> SearchAssetsAsync(string term, int? employeeId, int? departmentId, int take);
    Task<AssetSearchResult?> GetAssetAsync(int itemId);

    /// <summary>Returns the open request number that already covers this asset, or null.</summary>
    Task<string?> FindOpenReplacementAsync(int itemId);

    /// <summary>Decides whether the request waits for the department Supervisor or goes straight to IT.</summary>
    Task<AssetRoute> ResolveRouteAsync(AssetRequester requester);

    Task<(int Id, string Number)> CreateNewItemRequestAsync(AssetRequester requester, NewItemRequestInput input, string initialStatus);
    Task<(int Id, string Number)> CreateReplacementRequestAsync(AssetRequester requester, ReplacementRequestInput input, IReadOnlyList<AssetSearchResult> assets, string initialStatus);

    Task<List<AssetRequestListItem>> GetMyRequestsAsync(AssetRequester requester);
    Task<AssetRequestDetail?> GetMyRequestAsync(int assetRequestId, AssetRequester requester);
    Task<bool> CancelAsync(int assetRequestId, AssetRequester requester);
    /// <summary>Creates a replacement that waits for the IT assessment. Status PendingAssessment. Stores the requester's problem description.</summary>
    Task<(int Id, string Number)> CreateAssessmentRequestAsync(AssetRequester requester, IReadOnlyList<AssetSearchResult> assets, string problem, string initialStatus);
    /// <summary>Completes a replacement after the IT assessment: stores the reason and the IT recommendation and moves it to the approval chain.</summary>
    Task<bool> CompleteAssessmentAsync(int assetRequestId, AssetRequester requester, string reason, string itRecommendation, string newStatus);
    /// <summary>The IT Supervisors, with the address an email to them would use (their own, or none).</summary>
    Task<List<AssetEmailRecipient>> GetITSupervisorRecipientsAsync();

    /// <summary>Best-effort bell notification to the IT Supervisors in the Request Portal.</summary>
    Task NotifyItAsync(int assetRequestId, string requestNumber, string requesterName, string summary);

    /// <summary>Best-effort bell notification to the requester's department approvers in the Request Portal.</summary>
    Task NotifySupervisorsAsync(int assetRequestId, string requestNumber, string requesterName, string summary);
    /// <summary>Best-effort bell notification to the Managers of the requester's department and the IT Managers, for a request that starts at the Manager step.</summary>
    Task NotifyManagersAsync(int assetRequestId, string requestNumber, string requesterName, string summary);
    /// <summary>The people NotifySupervisorsAsync tells, with the address an email to them would use (their own, else their branch's, else none).</summary>
    Task<List<AssetEmailRecipient>> GetSupervisorRecipientsAsync(int assetRequestId);
    /// <summary>The people NotifyManagersAsync tells, with the address an email to them would use (their own, else their branch's, else none).</summary>
    Task<List<AssetEmailRecipient>> GetManagerRecipientsAsync(int assetRequestId);
    /// <summary>The on/off switch an administrator set on the Request Portal's Email Notifications page. Null when nobody has set it or the table is missing.</summary>
    Task<bool?> GetAssetEmailEnabledSettingAsync();
    /// <summary>One row in dbo.AssetEmailLog. Never throws, and does nothing while the table is missing.</summary>
    Task LogAssetEmailAsync(int assetRequestId, string requestNumber, string emailKind, AssetEmailRecipient? recipient, string subject, string status, string? detail);
}

public sealed class AssetRequestRepository : IAssetRequestRepository
{
    // Items that belong to the cartridge/consumable flow are not assets that can be requested here.
    private const string AssetItemFilter = @"
        i.Active = 1 AND i.ItemType = 'Hardware' AND i.CartridgeModelId IS NULL
        AND c.Name NOT LIKE '%Cartridge%' AND c.Name NOT LIKE '%Toner%' AND c.Name NOT LIKE '%Ink%'";

    private readonly IConnectionStringProvider _connectionStringProvider;
    private readonly ILogger<AssetRequestRepository> _logger;

    public AssetRequestRepository(IConnectionStringProvider connectionStringProvider, ILogger<AssetRequestRepository> logger)
    {
        _connectionStringProvider = connectionStringProvider;
        _logger = logger;
    }

    private SqlConnection NewConnection() => new(_connectionStringProvider.GetConnectionString());

    // Cached check for the columns added by Migration_AssetRequest_AllowAdRequester.sql. Once seen they are
    // remembered; while missing the check repeats every 20 seconds, so running the script needs no restart.
    private static bool _adColumnsPresent;
    private static DateTime _adColumnsCheckedAt = DateTime.MinValue;

    private static async Task<bool> HasAdColumnsAsync(SqlConnection con)
    {
        if (_adColumnsPresent) return true;
        if (DateTime.UtcNow - _adColumnsCheckedAt < TimeSpan.FromSeconds(20)) return false;

        using var cmd = new SqlCommand(@"
            SELECT CASE WHEN COL_LENGTH('dbo.AssetRequest', 'RequesterName') IS NOT NULL
                         AND COL_LENGTH('dbo.AssetRequest', 'RequesterAdAccount') IS NOT NULL
                         AND COL_LENGTH('dbo.AssetRequest', 'RequesterEmail') IS NOT NULL
                         AND EXISTS (SELECT 1 FROM sys.columns WHERE object_id = OBJECT_ID('dbo.AssetRequest')
                                     AND name = 'RequesterEmpId' AND is_nullable = 1)
                        THEN 1 ELSE 0 END", con);
        _adColumnsPresent = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        _adColumnsCheckedAt = DateTime.UtcNow;
        return _adColumnsPresent;
    }

    // The 'PendingSupervisor' status comes from Migration_AssetRequest_AddSupervisorStep.sql. While it is missing,
    // a request that would wait for a Supervisor cannot be saved, so the form says so instead of skipping the step.
    private static bool _supervisorStatusAllowed;
    private static DateTime _supervisorStatusCheckedAt = DateTime.MinValue;

    private static async Task<bool> SupervisorStatusAllowedAsync(SqlConnection con)
    {
        if (_supervisorStatusAllowed) return true;
        if (DateTime.UtcNow - _supervisorStatusCheckedAt < TimeSpan.FromSeconds(20)) return false;

        using var cmd = new SqlCommand(@"
            SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM sys.check_constraints
                                         WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'CK_AssetRequest_Status')
                          OR EXISTS (SELECT 1 FROM sys.check_constraints
                                     WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'CK_AssetRequest_Status'
                                       AND definition LIKE '%PendingSupervisor%')
                        THEN 1 ELSE 0 END", con);
        _supervisorStatusAllowed = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        _supervisorStatusCheckedAt = DateTime.UtcNow;
        return _supervisorStatusAllowed;
    }

    public async Task<AssetRoute> ResolveRouteAsync(AssetRequester requester)
    {
        if (!requester.HasOrganization)
            return new AssetRoute(AssetRequestStatus.PendingITSecretary, "No organization.", true);

        using var con = NewConnection();
        await con.OpenAsync();

        // Three facts decide the first step. The order is Supervisor -> Manager -> IT -> Comptroller.
        //   isManager     = the requester holds the Manager title. A Manager skips the Manager step, not the Supervisor step.
        //   isApprover    = the requester holds an approver title (Coordinator, Supervisor). They skip the Supervisor step.
        //   otherApprover = someone else in the requester's company, branch and department holds an approver title and has an
        //                   active account, so the Supervisor step can be answered.
        const string sql = @"
            SELECT
                CASE WHEN @Emp IS NOT NULL AND EXISTS (
                        SELECT 1 FROM dbo.Employee e
                        JOIN dbo.ApprovalRoleTitle art
                          ON art.IsActive = 1 AND art.ApprovalRole = 'Manager'
                         AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position)))
                        WHERE e.EmpId = @Emp) THEN 1 ELSE 0 END,
                CASE WHEN @Emp IS NOT NULL AND EXISTS (
                        SELECT 1 FROM dbo.Employee e
                        JOIN dbo.ApprovalRoleTitle art
                          ON art.IsActive = 1
                         AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position)))
                        WHERE e.EmpId = @Emp) THEN 1 ELSE 0 END,
                CASE WHEN EXISTS (
                        SELECT 1 FROM dbo.Employee a
                        JOIN dbo.[User] u ON u.EmpId = a.EmpId AND ISNULL(u.IsActive, 1) = 1
                        JOIN dbo.ApprovalRoleTitle art
                          ON art.IsActive = 1
                         AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(a.Position)))
                        WHERE ISNULL(a.Active, 1) = 1
                          AND a.ComId = @Com AND a.BranchId = @Branch AND a.DeptId = @Dept
                          AND a.EmpId <> ISNULL(@Emp, -1)) THEN 1 ELSE 0 END";
        using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@Emp", (object?)requester.EmployeeId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Com", requester.CompanyId!.Value);
        cmd.Parameters.AddWithValue("@Branch", requester.BranchId!.Value);
        cmd.Parameters.AddWithValue("@Dept", requester.DepartmentId!.Value);
        bool isManager;
        bool isApprover;
        bool otherApprover;
        using (var r = await cmd.ExecuteReaderAsync())
        {
            await r.ReadAsync();
            isManager = r.GetInt32(0) == 1;
            isApprover = r.GetInt32(1) == 1;
            otherApprover = r.GetInt32(2) == 1;
        }

        if (isManager)
            return otherApprover
                ? new AssetRoute(AssetRequestStatus.PendingSupervisor, "The requester is a Manager, so the Manager step is skipped. The department Supervisor approves first, then IT.", await SupervisorStatusAllowedAsync(con))
                : new AssetRoute(AssetRequestStatus.PendingITSecretary, "The requester is a Manager and nobody else in the department can approve the Supervisor step, so the request goes straight to the IT Secretary.", true);
        if (isApprover)
            return new AssetRoute(AssetRequestStatus.PendingManager, "The requester holds an approver position, so the Supervisor step is skipped. The Manager approves first.", true);
        return otherApprover
            ? new AssetRoute(AssetRequestStatus.PendingSupervisor, "The department Supervisor approves first.", await SupervisorStatusAllowedAsync(con))
            : new AssetRoute(AssetRequestStatus.PendingManager, "The department has no Supervisor who can approve, so the Manager approves first.", true);
    }

    public async Task<bool> SupportsAdRequestersAsync()
    {
        using var con = NewConnection();
        await con.OpenAsync();
        return await HasAdColumnsAsync(con);
    }

    /// <summary>Adds the WHERE parameters that identify "my" requests for either kind of requester.</summary>
    private static string OwnerClause(AssetRequester requester, SqlCommand cmd, bool adColumns, string alias = "r")
    {
        if (requester.EmployeeId.HasValue)
        {
            cmd.Parameters.AddWithValue("@OwnerEmp", requester.EmployeeId.Value);
            return $"{alias}.RequesterEmpId = @OwnerEmp";
        }

        // An AD account can only own requests once the migration has added the AD columns.
        if (!adColumns) return "1 = 0";

        cmd.Parameters.AddWithValue("@OwnerAd", requester.AdAccount ?? string.Empty);
        return $"{alias}.RequesterEmpId IS NULL AND {alias}.RequesterAdAccount = @OwnerAd";
    }

    public async Task<AssetRequester?> GetEmployeeAsync(int employeeId)
    {
        const string sql = @"
            SELECT e.EmpId, e.Name, e.Position, e.ComId, c.Name, e.BranchId, b.Name, e.DeptId, d.Name
            FROM dbo.Employee e
            LEFT JOIN dbo.Company c ON c.ComId = e.ComId
            LEFT JOIN dbo.Branch b ON b.BranchId = e.BranchId
            LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
            WHERE e.EmpId = @EmpId AND ISNULL(e.Active, 1) = 1";

        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@EmpId", employeeId);
        using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;

        return new AssetRequester
        {
            EmployeeId = r.GetInt32(0),
            Name = r.GetString(1),
            Position = r.IsDBNull(2) ? null : r.GetString(2),
            CompanyId = r.GetInt32(3),
            CompanyName = r.IsDBNull(4) ? null : r.GetString(4),
            BranchId = r.GetInt32(5),
            BranchName = r.IsDBNull(6) ? null : r.GetString(6),
            DepartmentId = r.IsDBNull(7) ? null : r.GetInt32(7),
            DepartmentName = r.IsDBNull(8) ? null : r.GetString(8)
        };
    }

    public async Task<List<AssetCategoryOption>> GetCategoriesAsync()
    {
        const string sql = @"
            SELECT c.CategoryId, c.Name
            FROM dbo.ItemCategory c
            WHERE c.Active = 1
              AND c.Name NOT LIKE '%Cartridge%' AND c.Name NOT LIKE '%Toner%' AND c.Name NOT LIKE '%Ink%'
            ORDER BY c.Name";

        var list = new List<AssetCategoryOption>();
        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new AssetCategoryOption { CategoryId = r.GetInt32(0), Name = r.GetString(1) });
        return list;
    }

    public async Task<List<AssetSearchResult>> SearchAssetsAsync(string term, int? employeeId, int? departmentId, int take)
    {
        string sql = $@"
            SELECT TOP (@Take) i.ItemId, i.Name, i.SerialNumber, i.ModelNumber, c.Name,
                   CASE
                       WHEN @EmpId IS NOT NULL AND EXISTS (SELECT 1 FROM dbo.SetItem si JOIN dbo.[Set] s ON s.SetId = si.SetId
                                    WHERE si.ItemId = i.ItemId AND s.ReceivedById = @EmpId) THEN 0
                       WHEN @DeptId IS NOT NULL AND EXISTS (SELECT 1 FROM dbo.SetItem si JOIN dbo.[Set] s ON s.SetId = si.SetId
                                    WHERE si.ItemId = i.ItemId AND s.CurrentDepartmentId = @DeptId) THEN 1
                       ELSE 2
                   END AS Rnk
            FROM dbo.Item i
            JOIN dbo.ItemCategory c ON c.CategoryId = i.CategoryId
            WHERE {AssetItemFilter}
              AND (i.Name LIKE @Like ESCAPE '\' OR i.SerialNumber LIKE @Like ESCAPE '\' OR i.ModelNumber LIKE @Like ESCAPE '\')
            ORDER BY Rnk, i.Name";

        var list = new List<AssetSearchResult>();
        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@Take", Math.Clamp(take, 1, 50));
        cmd.Parameters.AddWithValue("@EmpId", (object?)employeeId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@DeptId", (object?)departmentId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@Like", "%" + EscapeLike(term.Trim()) + "%");
        using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new AssetSearchResult
            {
                ItemId = r.GetInt32(0),
                Name = r.GetString(1),
                SerialNumber = r.IsDBNull(2) ? null : r.GetString(2),
                ModelNumber = r.IsDBNull(3) ? null : r.GetString(3),
                Category = r.IsDBNull(4) ? null : r.GetString(4),
                Rank = r.GetInt32(5)
            });
        }
        return list;
    }

    public async Task<AssetSearchResult?> GetAssetAsync(int itemId)
    {
        string sql = $@"
            SELECT i.ItemId, i.Name, i.SerialNumber, i.ModelNumber, c.Name
            FROM dbo.Item i
            JOIN dbo.ItemCategory c ON c.CategoryId = i.CategoryId
            WHERE i.ItemId = @ItemId AND {AssetItemFilter}";

        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@ItemId", itemId);
        using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new AssetSearchResult
        {
            ItemId = r.GetInt32(0),
            Name = r.GetString(1),
            SerialNumber = r.IsDBNull(2) ? null : r.GetString(2),
            ModelNumber = r.IsDBNull(3) ? null : r.GetString(3),
            Category = r.IsDBNull(4) ? null : r.GetString(4)
        };
    }

    public async Task<string?> FindOpenReplacementAsync(int itemId)
    {
        // A request is still open while it waits for an approval. An approved one stays open until the old asset has
        // been taken back (Asset Management), so the same asset cannot be filed again in the meantime.
        // Before Migration_AssetFulfillment_CreateTables.sql has run, there is no way to tell, so only pending ones count.
        const string sql = @"
            IF OBJECT_ID('dbo.AssetFulfillmentReturn', 'U') IS NULL
                SELECT TOP 1 r.RequestNumber
                FROM dbo.AssetRequest r
                JOIN dbo.AssetRequestItem i ON i.AssetRequestId = r.AssetRequestId
                WHERE i.ReplacesItemId = @ItemId
                  AND r.Status IN ('PendingAssessment', 'PendingSupervisor', 'PendingITSecretary', 'PendingIT', 'PendingManager', 'PendingITManager', 'PendingComptroller', 'PendingMaterials');
            ELSE
                EXEC sp_executesql N'
                    SELECT TOP 1 r.RequestNumber
                    FROM dbo.AssetRequest r
                    JOIN dbo.AssetRequestItem i ON i.AssetRequestId = r.AssetRequestId
                    WHERE i.ReplacesItemId = @ItemId
                      AND (r.Status IN (''PendingAssessment'', ''PendingSupervisor'', ''PendingITSecretary'', ''PendingIT'', ''PendingManager'', ''PendingITManager'', ''PendingComptroller'', ''PendingMaterials'')
                           OR (r.Status = ''Approved''
                               AND NOT EXISTS (SELECT 1 FROM dbo.AssetFulfillmentReturn fr WHERE fr.AssetRequestItemId = i.AssetRequestItemId)))',
                    N'@ItemId INT', @ItemId = @ItemId;";

        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@ItemId", itemId);
        var v = await cmd.ExecuteScalarAsync();
        return v == null || v == DBNull.Value ? null : (string)v;
    }

    public Task<(int Id, string Number)> CreateNewItemRequestAsync(AssetRequester requester, NewItemRequestInput input, string initialStatus) =>
        InsertAsync(requester, initialStatus, "New", input.Justification!.Trim(),
            input.Lines.Select(l => new RequestLine(
                ReplacesItemId: null,
                CategoryId: l.CategoryId,
                Description: l.Description!.Trim(),
                Model: string.IsNullOrWhiteSpace(l.Model) ? null : l.Model.Trim(),
                Quantity: l.Quantity)).ToList());

    public Task<(int Id, string Number)> CreateReplacementRequestAsync(
        AssetRequester requester, ReplacementRequestInput input, IReadOnlyList<AssetSearchResult> assets, string initialStatus)
    {
        // A replacement is always for assets in the register. IT decides what replaces each of them.
        return InsertAsync(requester, initialStatus, "Replacement", input.Justification!.Trim(),
            assets.Select(a =>
            {
                string description = $"Replacement for {a.Name}";
                if (description.Length > 400) description = description.Substring(0, 400);
                return new RequestLine(a.ItemId, null, description, null, 1);
            }).ToList());
    }

    /// <summary>One row of dbo.AssetRequestItem.</summary>
    private sealed record RequestLine(int? ReplacesItemId, int? CategoryId, string Description, string? Model, int Quantity);
    private async Task<(int Id, string Number)> InsertAsync(
        AssetRequester requester, string initialStatus, string type, string justification,
        IReadOnlyList<RequestLine> lines, string? assessmentNote = null)
    {
        if (lines.Count == 0 || lines.Count > AssetRequestInput.MaxLines)
            throw new InvalidOperationException($"A request needs between 1 and {AssetRequestInput.MaxLines} items.");

        if (!requester.HasOrganization)
            throw new InvalidOperationException("The requester has no company, branch and department.");

        if (justification.Length > 1000) justification = justification.Substring(0, 1000);

        using var con = NewConnection();
        await con.OpenAsync();
        bool adColumns = await HasAdColumnsAsync(con);
        if (requester.IsAdAccount && !adColumns)
            throw new InvalidOperationException("Requests from network accounts need Migration_AssetRequest_AllowAdRequester.sql.");

        using var tx = con.BeginTransaction();
        try
        {
            int id;
            string number;
            // AssessmentNote is written in the same INSERT as the request. Other callers leave the column out.
            string noteColumn = assessmentNote == null ? string.Empty : ", AssessmentNote";
            string noteValue = assessmentNote == null ? string.Empty : ", @AssessmentNote";
            string insertSql = adColumns
                ? $@"
                INSERT INTO dbo.AssetRequest
                    (RequestType, Status, RequesterEmpId, RequesterName, RequesterAdAccount, RequesterEmail,
                     ComId, BranchId, DepartmentId, Justification{noteColumn})
                VALUES (@Type, @Status, @Emp, @Name, @Ad, @Email, @Com, @Branch, @Dept, @Justification{noteValue});
                SELECT AssetRequestId, RequestNumber FROM dbo.AssetRequest WHERE AssetRequestId = SCOPE_IDENTITY();"
                : $@"
                INSERT INTO dbo.AssetRequest
                    (RequestType, Status, RequesterEmpId, ComId, BranchId, DepartmentId, Justification{noteColumn})
                VALUES (@Type, @Status, @Emp, @Com, @Branch, @Dept, @Justification{noteValue});
                SELECT AssetRequestId, RequestNumber FROM dbo.AssetRequest WHERE AssetRequestId = SCOPE_IDENTITY();";
            using (var cmd = new SqlCommand(insertSql, con, tx))
            {
                cmd.Parameters.AddWithValue("@Type", type);
                cmd.Parameters.AddWithValue("@Status", initialStatus);
                cmd.Parameters.AddWithValue("@Emp", (object?)requester.EmployeeId ?? DBNull.Value);
                // The name, AD account and email are only stored for AD requesters; employees are read from dbo.Employee.
                if (adColumns)
                {
                    cmd.Parameters.AddWithValue("@Name", requester.IsAdAccount ? Truncate(requester.Name, 150) : DBNull.Value);
                    cmd.Parameters.AddWithValue("@Ad", requester.IsAdAccount && requester.AdAccount != null ? Truncate(requester.AdAccount, 256) : DBNull.Value);
                    cmd.Parameters.AddWithValue("@Email", requester.IsAdAccount && requester.Email != null ? Truncate(requester.Email, 255) : DBNull.Value);
                }
                cmd.Parameters.AddWithValue("@Com", requester.CompanyId!.Value);
                cmd.Parameters.AddWithValue("@Branch", requester.BranchId!.Value);
                cmd.Parameters.AddWithValue("@Dept", requester.DepartmentId!.Value);
                cmd.Parameters.AddWithValue("@Justification", justification);
                if (assessmentNote != null)
                    cmd.Parameters.AddWithValue("@AssessmentNote", Truncate(assessmentNote, 1000) ?? string.Empty);
                using var r = await cmd.ExecuteReaderAsync();
                await r.ReadAsync();
                id = r.GetInt32(0);
                number = r.GetString(1);
            }

            foreach (var line in lines)
            {
                using var cmd = new SqlCommand(@"
                    INSERT INTO dbo.AssetRequestItem
                        (AssetRequestId, ReplacesItemId, RequestedCategoryId, RequestedDescription, RequestedModel, RequestedQuantity)
                    VALUES (@Id, @Replaces, @Category, @Description, @Model, @Qty)", con, tx);
                cmd.Parameters.AddWithValue("@Id", id);
                cmd.Parameters.AddWithValue("@Replaces", (object?)line.ReplacesItemId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Category", (object?)line.CategoryId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Description", line.Description);
                cmd.Parameters.AddWithValue("@Model", (object?)line.Model ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Qty", line.Quantity);
                await cmd.ExecuteNonQueryAsync();
            }

            tx.Commit();
            return (id, number);
        }
        catch
        {
            try { tx.Rollback(); } catch { /* connection already lost */ }
            throw;
        }
    }

    public async Task<List<AssetRequestListItem>> GetMyRequestsAsync(AssetRequester requester)
    {
        using var con = NewConnection();
        await con.OpenAsync();
        bool adColumns = await HasAdColumnsAsync(con);
        using var cmd = new SqlCommand();
        cmd.Connection = con;
        string owner = OwnerClause(requester, cmd, adColumns);
        cmd.CommandText = $@"
            SELECT r.AssetRequestId, r.RequestNumber, r.RequestType, r.Status, r.CreatedDate, r.CompletedDate,
                   (SELECT TOP 1 COALESCE(i.DecidedDescription, i.RequestedDescription)
                    FROM dbo.AssetRequestItem i WHERE i.AssetRequestId = r.AssetRequestId ORDER BY i.AssetRequestItemId)
                   + CASE WHEN (SELECT COUNT(*) FROM dbo.AssetRequestItem x WHERE x.AssetRequestId = r.AssetRequestId) > 1
                          THEN ' (+' + CAST((SELECT COUNT(*) FROM dbo.AssetRequestItem x WHERE x.AssetRequestId = r.AssetRequestId) - 1 AS VARCHAR(10)) + ' more)'
                          ELSE '' END
            FROM dbo.AssetRequest r
            WHERE {owner}
            ORDER BY r.CreatedDate DESC";

        var list = new List<AssetRequestListItem>();
        using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            list.Add(new AssetRequestListItem
            {
                AssetRequestId = r.GetInt32(0),
                RequestNumber = r.GetString(1),
                RequestType = r.GetString(2),
                Status = r.GetString(3),
                CreatedDate = r.GetDateTime(4),
                CompletedDate = r.IsDBNull(5) ? null : r.GetDateTime(5),
                ItemSummary = r.IsDBNull(6) ? string.Empty : r.GetString(6)
            });
        }
        return list;
    }

    public async Task<AssetRequestDetail?> GetMyRequestAsync(int assetRequestId, AssetRequester requester)
    {
        using var con = NewConnection();
        await con.OpenAsync();

        AssetRequestDetail? detail;
        bool adColumns = await HasAdColumnsAsync(con);
        using (var cmd = new SqlCommand())
        {
            cmd.Connection = con;
            string owner = OwnerClause(requester, cmd, adColumns);
            cmd.Parameters.AddWithValue("@Id", assetRequestId);
            cmd.CommandText = $@"
                SELECT r.AssetRequestId, r.RequestNumber, r.RequestType, r.Status, r.Justification, r.RejectionReason,
                       {(adColumns ? "COALESCE(e.Name, r.RequesterName)" : "e.Name")}, c.Name, b.Name, d.Name, r.CreatedDate, r.CompletedDate, r.AssessmentNote, r.ITRecommendation, r.PurchaseRequestNo
                FROM dbo.AssetRequest r
                LEFT JOIN dbo.Employee e ON e.EmpId = r.RequesterEmpId
                LEFT JOIN dbo.Company c ON c.ComId = r.ComId
                LEFT JOIN dbo.Branch b ON b.BranchId = r.BranchId
                LEFT JOIN dbo.Department d ON d.DeptId = r.DepartmentId
                WHERE r.AssetRequestId = @Id AND {owner}";
            using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;
            detail = new AssetRequestDetail
            {
                AssetRequestId = r.GetInt32(0),
                RequestNumber = r.GetString(1),
                RequestType = r.GetString(2),
                Status = r.GetString(3),
                Justification = r.GetString(4),
                RejectionReason = r.IsDBNull(5) ? null : r.GetString(5),
                RequesterName = r.IsDBNull(6) ? null : r.GetString(6),
                CompanyName = r.IsDBNull(7) ? null : r.GetString(7),
                BranchName = r.IsDBNull(8) ? null : r.GetString(8),
                DepartmentName = r.IsDBNull(9) ? null : r.GetString(9),
                CreatedDate = r.GetDateTime(10),
                CompletedDate = r.IsDBNull(11) ? null : r.GetDateTime(11),
                  AssessmentNote = r.IsDBNull(12) ? null : r.GetString(12),
                  ITRecommendation = r.IsDBNull(13) ? null : r.GetString(13),
                  PurchaseRequestNo = r.IsDBNull(14) ? null : r.GetString(14)
            };
        }

        using (var cmd = new SqlCommand(@"
            SELECT ri.Name, ri.SerialNumber, ri.ModelNumber, cat.Name,
                   i.RequestedDescription, i.RequestedModel, i.RequestedQuantity,
                   i.DecidedDescription, i.DecidedModel, i.DecidedQuantity
            FROM dbo.AssetRequestItem i
            LEFT JOIN dbo.Item ri ON ri.ItemId = i.ReplacesItemId
            LEFT JOIN dbo.ItemCategory cat ON cat.CategoryId = i.RequestedCategoryId
            WHERE i.AssetRequestId = @Id
            ORDER BY i.AssetRequestItemId", con))
        {
            cmd.Parameters.AddWithValue("@Id", assetRequestId);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                detail.Lines.Add(new AssetRequestLine
                {
                    ReplacesName = r.IsDBNull(0) ? null : r.GetString(0),
                    ReplacesSerialNumber = r.IsDBNull(1) ? null : r.GetString(1),
                    ReplacesModelNumber = r.IsDBNull(2) ? null : r.GetString(2),
                    CategoryName = r.IsDBNull(3) ? null : r.GetString(3),
                    RequestedDescription = r.GetString(4),
                    RequestedModel = r.IsDBNull(5) ? null : r.GetString(5),
                    RequestedQuantity = r.GetInt32(6),
                    DecidedDescription = r.IsDBNull(7) ? null : r.GetString(7),
                    DecidedModel = r.IsDBNull(8) ? null : r.GetString(8),
                    DecidedQuantity = r.IsDBNull(9) ? null : r.GetInt32(9)
                });
            }
        }

        using (var cmd = new SqlCommand(@"
            SELECT p.StepOrder, p.ApprovalRole, p.Decision, COALESCE(pe.Name, pu.Name), p.Remarks, p.DecidedAt
            FROM dbo.AssetRequestApproval p
            LEFT JOIN dbo.Employee pe ON pe.EmpId = p.ApproverEmpId
            LEFT JOIN dbo.[User] pu ON pu.UserId = p.ApproverUserId
            WHERE p.AssetRequestId = @Id
            ORDER BY p.StepOrder", con))
        {
            cmd.Parameters.AddWithValue("@Id", assetRequestId);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                detail.Steps.Add(new AssetRequestStep
                {
                    StepOrder = Convert.ToInt32(r.GetValue(0)),
                    Role = r.GetString(1),
                    Decision = r.GetString(2),
                    ApproverName = r.IsDBNull(3) ? null : r.GetString(3),
                    Remarks = r.IsDBNull(4) ? null : r.GetString(4),
                    DecidedAt = r.IsDBNull(5) ? null : r.GetDateTime(5)
                });
            }
        }

        using (var cmd = new SqlCommand(@"
            SELECT a.Recommendation, cn.ConditionName, a.Findings, COALESCE(ae.Name, au.Name), a.AssessedAt, ai.Name
            FROM dbo.AssetRequestAssessment a
            LEFT JOIN dbo.AssetRequestItem ari ON ari.AssetRequestItemId = a.AssetRequestItemId
            LEFT JOIN dbo.Item ai ON ai.ItemId = ari.ReplacesItemId
            LEFT JOIN dbo.Condition cn ON cn.ConditionID = a.ConditionId
            LEFT JOIN dbo.[User] au ON au.UserId = a.AssessedByUserId
            LEFT JOIN dbo.Employee ae ON ae.EmpId = au.EmpId
            WHERE a.AssetRequestId = @Id
            ORDER BY a.AssessmentId", con))
        {
            cmd.Parameters.AddWithValue("@Id", assetRequestId);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                detail.Assessments.Add(new AssetRequestAssessmentInfo
                {
                    Recommendation = r.GetString(0),
                    ConditionName = r.IsDBNull(1) ? null : r.GetString(1),
                    Findings = r.IsDBNull(2) ? null : r.GetString(2),
                    AssessedByName = r.IsDBNull(3) ? null : r.GetString(3),
                    AssessedAt = r.GetDateTime(4),
                    AssetName = r.IsDBNull(5) ? null : r.GetString(5)
                });
            }
        }

        if (detail.Status == AssetRequestStatus.Approved)
            detail.Fulfillment = await ReadFulfillmentAsync(con, assetRequestId);

        return detail;
    }

    /// <summary>
    /// Where the approved request stands in Asset Management. Null while Migration_AssetFulfillment_CreateTables.sql has
    /// not run, so the status page works with or without it.
    /// </summary>
    private async Task<AssetFulfillmentInfo?> ReadFulfillmentAsync(SqlConnection con, int assetRequestId)
    {
        try
        {
            AssetFulfillmentInfo? info = null;
            using (var cmd = new SqlCommand(@"
                SELECT Stage, RequiredUnits, ReceivedUnits, IssuedUnits, ReplaceLines, ReturnedLines
                FROM dbo.vw_AssetFulfillment WHERE AssetRequestId = @Id", con))
            {
                cmd.Parameters.AddWithValue("@Id", assetRequestId);
                using var r = await cmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                    info = new AssetFulfillmentInfo
                    {
                        Stage = r.GetString(0),
                        Required = r.GetInt32(1),
                        Received = r.GetInt32(2),
                        Issued = r.GetInt32(3),
                        ReplaceLines = r.GetInt32(4),
                        Returned = r.GetInt32(5)
                    };
            }
            if (info == null) return null;

            using (var cmd = new SqlCommand(@"
                SELECT it.Name, u.SerialNumber, u.IssuedAt
                FROM dbo.AssetFulfillmentUnit u
                JOIN dbo.Item it ON it.ItemId = u.ItemId
                WHERE u.AssetRequestId = @Id AND u.Status = 'Issued'
                ORDER BY u.UnitId", con))
            {
                cmd.Parameters.AddWithValue("@Id", assetRequestId);
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    info.IssuedUnits.Add(new AssetIssuedUnit
                    {
                        ItemName = r.GetString(0),
                        SerialNumber = r.IsDBNull(1) ? null : r.GetString(1),
                        IssuedAt = r.GetDateTime(2)
                    });
            }
            return info;
        }
        catch (SqlException ex) when (ex.Number == 208)
        {
            return null;   // the view does not exist yet
        }
    }

    public async Task<bool> CancelAsync(int assetRequestId, AssetRequester requester)
    {
        using var con = NewConnection();
        await con.OpenAsync();
        bool adColumns = await HasAdColumnsAsync(con);
        using var cmd = new SqlCommand();
        cmd.Connection = con;
        string owner = OwnerClause(requester, cmd, adColumns);
        cmd.Parameters.AddWithValue("@Id", assetRequestId);
        cmd.CommandText = $@"
            UPDATE r
            SET Status = 'Cancelled', ModifiedDate = SYSUTCDATETIME(), CompletedDate = SYSUTCDATETIME()
            FROM dbo.AssetRequest r
            WHERE r.AssetRequestId = @Id AND {owner}
              AND (r.Status IN ('PendingAssessment', 'PendingSupervisor', 'PendingITSecretary', 'PendingIT')
                   OR (r.Status = 'PendingManager' AND NOT EXISTS (SELECT 1 FROM dbo.AssetRequestApproval x
                                                                 WHERE x.AssetRequestId = r.AssetRequestId
                                                                   AND x.ApprovalRole = 'IT' AND x.Decision = 'Approved')))";
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task NotifyItAsync(int assetRequestId, string requestNumber, string requesterName, string summary)
    {
        // Same shape the Request Portal writes: PortalId is resolved from the portal key.
        const string sql = @"
            INSERT INTO dbo.Notification (UserId, Title, Message, NotificationType, ReferenceId, PortalId)
            SELECT DISTINCT u.UserId, @Title, @Message, 'ASSET_PENDING_IT', @Id,
                   (SELECT PortalId FROM dbo.Portal WHERE PortalKey = 'RequesterPortal')
            FROM dbo.[User] u
            JOIN dbo.Employee e   ON e.EmpId = u.EmpId
            JOIN dbo.Department d ON d.DeptId = e.DeptId
            WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
              AND e.EmpId <> ISNULL((SELECT RequesterEmpId FROM dbo.AssetRequest WHERE AssetRequestId = @Id), 0)
              AND (d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')
              AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                          WHERE art.IsActive = 1 AND art.ApprovalRole = 'Supervisor'
                            AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))
              AND EXISTS (SELECT 1 FROM dbo.Portal WHERE PortalKey = 'RequesterPortal')";

        try
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Id", assetRequestId);
            cmd.Parameters.AddWithValue("@Title", Truncate($"New asset request {requestNumber} for IT review", 200));
            cmd.Parameters.AddWithValue("@Message", Truncate($"{requesterName} requested: {summary}.", 1000));
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            // The request is already saved; a missing bell notification must not fail the submission.
            _logger.LogWarning(ex, "Could not notify IT about asset request {RequestNumber}.", requestNumber);
        }
    }

    public async Task<List<AssetEmailRecipient>> GetSupervisorRecipientsAsync(int assetRequestId)
    {
        // The same people NotifySupervisorsAsync writes a bell notification for.
        const string sql = @"
            SELECT DISTINCT u.UserId, e.Name,
                (SELECT TOP 1 ea.EmailAddress
                 FROM dbo.EmployeeEmail ee
                 JOIN dbo.EmailAddress ea ON ea.EmailId = ee.EmailId
                 WHERE ee.EmpId = e.EmpId AND ee.IsActive = 1 AND ea.IsActive = 1
                 ORDER BY ee.IsPrimary DESC, ee.EmailId) AS OwnEmail,
                (SELECT ea2.EmailAddress
                 FROM dbo.Branch b
                 JOIN dbo.EmailAddress ea2 ON ea2.EmailId = b.EmailId
                 WHERE b.BranchId = e.BranchId AND ea2.IsActive = 1) AS BranchEmail
            FROM dbo.AssetRequest r
            JOIN dbo.Employee e ON e.ComId = r.ComId AND e.BranchId = r.BranchId AND e.DeptId = r.DepartmentId
            JOIN dbo.[User] u ON u.EmpId = e.EmpId
            WHERE r.AssetRequestId = @Id
              AND ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
              AND e.EmpId <> ISNULL(r.RequesterEmpId, 0)
              AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                          WHERE art.IsActive = 1
                            AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))";

        var list = new List<AssetEmailRecipient>();
        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@Id", assetRequestId);
        using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            string? own = r.IsDBNull(2) ? null : r.GetString(2).Trim();
            string? branch = r.IsDBNull(3) ? null : r.GetString(3).Trim();
            var rec = new AssetEmailRecipient { UserId = r.GetInt32(0), Name = r.IsDBNull(1) ? string.Empty : r.GetString(1) };
            if (!string.IsNullOrEmpty(own)) { rec.Address = own; rec.Source = "Own"; }
            else if (!string.IsNullOrEmpty(branch)) { rec.Address = branch; rec.Source = "Branch"; }
            list.Add(rec);
        }
        return list;
    }

    public async Task<bool?> GetAssetEmailEnabledSettingAsync()
    {
        try
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                IF OBJECT_ID('dbo.AssetEmailSetting', 'U') IS NULL SELECT CAST(NULL AS NVARCHAR(200));
                ELSE SELECT SettingValue FROM dbo.AssetEmailSetting WHERE SettingKey = 'Enabled'", con);
            var v = await cmd.ExecuteScalarAsync();
            if (v == null || v == DBNull.Value) return null;
            return string.Equals(Convert.ToString(v), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read the asset email on/off setting; using the configuration value.");
            return null;
        }
    }

    public async Task LogAssetEmailAsync(int assetRequestId, string requestNumber, string emailKind, AssetEmailRecipient? recipient, string subject, string status, string? detail)
    {
        try
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                IF OBJECT_ID('dbo.AssetEmailLog', 'U') IS NOT NULL
                    INSERT INTO dbo.AssetEmailLog
                        (Portal, AssetRequestId, RequestNumber, EmailKind, RecipientUserId, RecipientName, RecipientAddress, Subject, Status, Detail)
                    VALUES ('SystemsPortal', @Req, @Num, @Kind, @User, @Name, @Addr, @Subject, @Status, @Detail)", con);
            cmd.Parameters.AddWithValue("@Req", assetRequestId);
            cmd.Parameters.AddWithValue("@Num", Truncate(requestNumber, 30));
            cmd.Parameters.AddWithValue("@Kind", Truncate(emailKind, 30));
            cmd.Parameters.AddWithValue("@User", (object?)recipient?.UserId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Name", (object?)Truncate(recipient?.Name, 150) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Addr", (object?)Truncate(recipient?.Address, 255) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Subject", Truncate(subject, 300) ?? string.Empty);
            cmd.Parameters.AddWithValue("@Status", status);
            cmd.Parameters.AddWithValue("@Detail", (object?)Truncate(detail, 500) ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not write the asset email log row.");
        }
    }
    public async Task NotifySupervisorsAsync(int assetRequestId, string requestNumber, string requesterName, string summary)
    {
        // Everyone who holds an approver title in the requester's company, branch and department (the same people
        // the cartridge approval queue shows the request to), except the requester.
        const string sql = @"
            INSERT INTO dbo.Notification (UserId, Title, Message, NotificationType, ReferenceId, PortalId)
            SELECT DISTINCT u.UserId, @Title, @Message, 'ASSET_PENDING_SUPERVISOR', @Id,
                   (SELECT PortalId FROM dbo.Portal WHERE PortalKey = 'RequesterPortal')
            FROM dbo.AssetRequest r
            JOIN dbo.Employee e ON e.ComId = r.ComId AND e.BranchId = r.BranchId AND e.DeptId = r.DepartmentId
            JOIN dbo.[User] u ON u.EmpId = e.EmpId
            WHERE r.AssetRequestId = @Id
              AND ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
              AND e.EmpId <> ISNULL(r.RequesterEmpId, 0)
              AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                          WHERE art.IsActive = 1
                            AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))
              AND EXISTS (SELECT 1 FROM dbo.Portal WHERE PortalKey = 'RequesterPortal')";

        try
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Id", assetRequestId);
            cmd.Parameters.AddWithValue("@Title", Truncate($"Asset request {requestNumber} needs your approval", 200));
            cmd.Parameters.AddWithValue("@Message", Truncate($"{requesterName} requested: {summary}. It is waiting for your department Supervisor approval.", 1000));
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not notify the Supervisors about asset request {RequestNumber}.", requestNumber);
        }
    }

    // Department Managers of the requester (same company, branch and department), plus Managers of the IT department.
    // Shared by the bell notification and the email recipients, so both reach the same people.
    private const string ManagerRecipientFilter = @"
              AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                          WHERE art.IsActive = 1 AND art.ApprovalRole = 'Manager'
                            AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))
              AND ((e.ComId = r.ComId AND e.BranchId = r.BranchId AND e.DeptId = r.DepartmentId)
                   OR d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')";

    public async Task NotifyManagersAsync(int assetRequestId, string requestNumber, string requesterName, string summary)
    {
        const string sql = @"
            INSERT INTO dbo.Notification (UserId, Title, Message, NotificationType, ReferenceId, PortalId)
            SELECT DISTINCT u.UserId, @Title, @Message, 'ASSET_PENDING_MANAGER', @Id,
                   (SELECT PortalId FROM dbo.Portal WHERE PortalKey = 'RequesterPortal')
            FROM dbo.AssetRequest r
            JOIN dbo.Employee e ON e.EmpId <> ISNULL(r.RequesterEmpId, 0)
            JOIN dbo.[User] u ON u.EmpId = e.EmpId
            LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
            WHERE r.AssetRequestId = @Id
              AND ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
              AND EXISTS (SELECT 1 FROM dbo.Portal WHERE PortalKey = 'RequesterPortal')" + ManagerRecipientFilter;

        try
        {
            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@Id", assetRequestId);
            cmd.Parameters.AddWithValue("@Title", Truncate($"Asset request {requestNumber} needs your approval", 200));
            cmd.Parameters.AddWithValue("@Message", Truncate($"{requesterName} requested: {summary}. It is waiting for your approval.", 1000));
            await cmd.ExecuteNonQueryAsync();
        }
        catch (Exception ex)
        {
            // The request is already saved; a missing bell notification must not fail the submission.
            _logger.LogWarning(ex, "Could not notify the Managers about asset request {RequestNumber}.", requestNumber);
        }
    }

    public async Task<List<AssetEmailRecipient>> GetManagerRecipientsAsync(int assetRequestId)
    {
        const string sql = @"
            SELECT DISTINCT u.UserId, e.Name,
                (SELECT TOP 1 ea.EmailAddress
                 FROM dbo.EmployeeEmail ee
                 JOIN dbo.EmailAddress ea ON ea.EmailId = ee.EmailId
                 WHERE ee.EmpId = e.EmpId AND ee.IsActive = 1 AND ea.IsActive = 1
                 ORDER BY ee.IsPrimary DESC, ee.EmailId) AS OwnEmail,
                (SELECT ea2.EmailAddress
                 FROM dbo.Branch b
                 JOIN dbo.EmailAddress ea2 ON ea2.EmailId = b.EmailId
                 WHERE b.BranchId = e.BranchId AND ea2.IsActive = 1) AS BranchEmail
            FROM dbo.AssetRequest r
            JOIN dbo.Employee e ON e.EmpId <> ISNULL(r.RequesterEmpId, 0)
            JOIN dbo.[User] u ON u.EmpId = e.EmpId
            LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
            WHERE r.AssetRequestId = @Id
              AND ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1" + ManagerRecipientFilter;

        var list = new List<AssetEmailRecipient>();
        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        cmd.Parameters.AddWithValue("@Id", assetRequestId);
        using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync())
        {
            string? own = rd.IsDBNull(2) ? null : rd.GetString(2).Trim();
            string? branch = rd.IsDBNull(3) ? null : rd.GetString(3).Trim();
            var rec = new AssetEmailRecipient { UserId = rd.GetInt32(0), Name = rd.IsDBNull(1) ? string.Empty : rd.GetString(1) };
            if (!string.IsNullOrEmpty(own)) { rec.Address = own; rec.Source = "Own"; }
            else if (!string.IsNullOrEmpty(branch)) { rec.Address = branch; rec.Source = "Branch"; }
            list.Add(rec);
        }
        return list;
    }

    public async Task<(int Id, string Number)> CreateAssessmentRequestAsync(AssetRequester requester, IReadOnlyList<AssetSearchResult> assets, string problem, string initialStatus)
    {
        // A replacement follows the same approval route as a new item. IT decides the item after the approvals.
        string note = Truncate(problem.Trim(), 1000) ?? string.Empty;
        // The note is written in the same INSERT as the request, so both are saved together or not at all.
        return await InsertAsync(requester, initialStatus, "Replacement", note,
            assets.Select(a =>
            {
                string description = $"Replacement for {a.Name}";
                if (description.Length > 400) description = description.Substring(0, 400);
                return new RequestLine(a.ItemId, null, description, null, 1);
            }).ToList(), note);
    }

    public async Task<bool> CompleteAssessmentAsync(int assetRequestId, AssetRequester requester, string reason, string itRecommendation, string newStatus)
    {
        using var con = NewConnection();
        await con.OpenAsync();
        bool adColumns = await HasAdColumnsAsync(con);
        using var cmd = new SqlCommand();
        cmd.Connection = con;
        string owner = OwnerClause(requester, cmd, adColumns);
        cmd.Parameters.AddWithValue("@Id", assetRequestId);
        cmd.Parameters.AddWithValue("@Reason", Truncate(reason, 1000) ?? string.Empty);
        cmd.Parameters.AddWithValue("@Recommendation", Truncate(itRecommendation, 1000) ?? string.Empty);
        cmd.Parameters.AddWithValue("@Status", newStatus);
        cmd.CommandText = $@"
            UPDATE r
            SET Justification = @Reason, ITRecommendation = @Recommendation, Status = @Status, ModifiedDate = SYSUTCDATETIME()
            FROM dbo.AssetRequest r
            WHERE r.AssetRequestId = @Id AND {owner} AND r.Status = 'PendingAssessment'";
        return await cmd.ExecuteNonQueryAsync() > 0;
    }

    public async Task<List<AssetEmailRecipient>> GetITSupervisorRecipientsAsync()
    {
        const string sql = @"
            SELECT DISTINCT u.UserId, e.Name,
                (SELECT TOP 1 ea.EmailAddress
                 FROM dbo.EmployeeEmail ee
                 JOIN dbo.EmailAddress ea ON ea.EmailId = ee.EmailId
                 WHERE ee.EmpId = e.EmpId AND ee.IsActive = 1 AND ea.IsActive = 1
                 ORDER BY ee.IsPrimary DESC, ee.EmailId) AS OwnEmail
            FROM dbo.Employee e
            JOIN dbo.Department d ON d.DeptId = e.DeptId
            JOIN dbo.[User] u ON u.EmpId = e.EmpId AND ISNULL(u.IsActive, 1) = 1
            JOIN dbo.ApprovalRoleTitle art ON art.IsActive = 1 AND art.ApprovalRole = 'Supervisor'
                 AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position)))
            WHERE ISNULL(e.Active, 1) = 1
              AND (d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')";

        var list = new List<AssetEmailRecipient>();
        using var con = NewConnection();
        await con.OpenAsync();
        using var cmd = new SqlCommand(sql, con);
        using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync())
        {
            string? own = rd.IsDBNull(2) ? null : rd.GetString(2).Trim();
            var rec = new AssetEmailRecipient { UserId = rd.GetInt32(0), Name = rd.IsDBNull(1) ? string.Empty : rd.GetString(1) };
            if (!string.IsNullOrEmpty(own)) { rec.Address = own; rec.Source = "Own"; }
            list.Add(rec);
        }
        return list;
    }

    private static string EscapeLike(string s) =>
        s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    private static string? Truncate(string? s, int max) => s == null ? null : (s.Length <= max ? s : s.Substring(0, max));
}




