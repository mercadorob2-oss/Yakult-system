using System.Data;
using Microsoft.Data.SqlClient;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.Repositories
{
    /// <summary>
    /// The signed-in user as seen by the asset request workflow. Built from the session
    /// (never from posted form values).
    /// </summary>
    public class AssetActor
    {
        public int UserId { get; set; }
        public int? EmployeeId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? Position { get; set; }
        public int? CompanyId { get; set; }
        public string? CompanyName { get; set; }
        public int? BranchId { get; set; }
        public string? BranchName { get; set; }
        public int? DepartmentId { get; set; }
        public bool IsDeveloper { get; set; }
        public bool IsITDepartment { get; set; }
        public string? IpAddress { get; set; }
    }

    public interface IAssetRequestWebRepository
    {
        Task<AssetAccessInfo> GetAccessAsync(AssetActor actor);
        Task<(int PendingSupervisor, int PendingIT, int PendingManager, int PendingComptroller)> GetPendingCountsAsync(AssetActor actor, AssetAccessInfo access);
        /// <summary>Pending requests in one role's queue (used for the IT Manager card).</summary>
        Task<int> GetQueueCountAsync(string role, AssetActor actor, AssetAccessInfo access);
        Task<List<AssetRequestViewModel>> GetQueueAsync(string role, AssetActor actor, AssetAccessInfo access);
        Task<AssetRequestViewModel?> GetByIdAsync(int assetRequestId, bool includeSignatures);
        Task<List<AssetLookupOption>> GetConditionsAsync();
        /// <summary>True once Migration_AssetRequest_AddSupervisorStep.sql has allowed the Supervisor and IT steps.</summary>
        Task<bool> SupportsApprovalChainAsync();
        Task<AssetStepResult> SaveItDecisionAsync(AssetItDecisionInput input, AssetActor actor, AssetAccessInfo access);
        Task<AssetStepResult> ApproveAsync(AssetApproveInput input, AssetActor actor, AssetAccessInfo access);
        Task<AssetStepResult> RejectAsync(AssetRejectInput input, AssetActor actor, AssetAccessInfo access);
        Task<(List<AssetRequestViewModel> Items, int TotalCount)> GetHistoryAsync(
            AssetActor actor, AssetAccessInfo access, string? search, string? status, int page, int pageSize);

        // Notification recipients.
        Task<List<int>> GetRoleUserIdsAsync(string role, int comId, int branchId, int departmentId);
        Task<int?> GetUserIdForEmployeeAsync(int employeeId);
    }

    public class AssetRequestWebRepository : IAssetRequestWebRepository
    {
        private const int MaxSignatureChars = 8_000_000; // ~5 MB file as base64 data URL

        private readonly IConnectionStringProvider _conn;
        private readonly ILogger<AssetRequestWebRepository> _logger;

        public AssetRequestWebRepository(IConnectionStringProvider conn, ILogger<AssetRequestWebRepository> logger)
        {
            _conn = conn;
            _logger = logger;
        }

        // Matches an Employee.Position against the active Manager titles in dbo.ApprovalRoleTitle (read only).
        private const string ManagerPositionPredicate = @"
            EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                    WHERE art.IsActive = 1 AND art.ApprovalRole = 'Manager'
                      AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM({0}))))";

        // An AssetApprover row is usable when active and inside its optional validity window.
        private const string ApproverActivePredicate = @"
            a.IsActive = 1
            AND (a.ValidFrom IS NULL OR a.ValidFrom <= CAST(GETDATE() AS DATE))
            AND (a.ValidTo   IS NULL OR a.ValidTo   >= CAST(GETDATE() AS DATE))";

        // The AD-requester columns come from Migration_AssetRequest_AllowAdRequester.sql. Until that script
        // has run, the portal falls back to employee-only queries instead of failing. Once the columns are
        // seen they are remembered; while they are missing the check repeats every 20 seconds.
        private static bool _adColumnsPresent;
        private static DateTime _adColumnsCheckedAt = DateTime.MinValue;

        // The Supervisor and IT signatures are stored as 'Supervisor' and 'IT' rows in dbo.AssetRequestApproval, and a
        // request waits for the Supervisor with status 'PendingSupervisor'. Both need the constraints changed by
        // Migration_AssetRequest_AddSupervisorStep.sql. Until it has run, the IT review is refused with a clear
        // message instead of failing in the database.
        private static bool _chainAllowed;
        private static DateTime _chainCheckedAt = DateTime.MinValue;

        public async Task<bool> SupportsApprovalChainAsync()
        {
            if (_chainAllowed) return true;
            if (DateTime.UtcNow - _chainCheckedAt < TimeSpan.FromSeconds(20)) return false;

            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                SELECT CASE
                    WHEN (NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.AssetRequestApproval') AND name = 'CK_AssetRequestApproval_Role')
                          OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.AssetRequestApproval') AND name = 'CK_AssetRequestApproval_Role'
                                       AND definition LIKE '%''IT''%' AND definition LIKE '%''Supervisor''%' AND definition LIKE '%ITManager%' AND definition LIKE '%ITSecretary%' AND definition LIKE '%Materials%'))
                     AND (NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'CK_AssetRequest_Status')
                          OR EXISTS (SELECT 1 FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('dbo.AssetRequest') AND name = 'CK_AssetRequest_Status'
                                       AND definition LIKE '%PendingSupervisor%' AND definition LIKE '%PendingITManager%' AND definition LIKE '%PendingITSecretary%' AND definition LIKE '%PendingMaterials%'))
                    THEN 1 ELSE 0 END", con);
            _chainAllowed = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
            _chainCheckedAt = DateTime.UtcNow;
            return _chainAllowed;
        }
        private static async Task<bool> HasAdColumnsAsync(SqlConnection con)
        {
            if (_adColumnsPresent) return true;
            if (DateTime.UtcNow - _adColumnsCheckedAt < TimeSpan.FromSeconds(20)) return false;

            using var cmd = new SqlCommand(@"
                SELECT CASE WHEN COL_LENGTH('dbo.AssetRequest', 'RequesterName') IS NOT NULL
                             AND COL_LENGTH('dbo.AssetRequest', 'RequesterAdAccount') IS NOT NULL
                             AND COL_LENGTH('dbo.AssetRequest', 'RequesterEmail') IS NOT NULL
                            THEN 1 ELSE 0 END", con);
            _adColumnsPresent = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
            _adColumnsCheckedAt = DateTime.UtcNow;
            return _adColumnsPresent;
        }

        // ── Access ───────────────────────────────────────────────────────────

        public async Task<AssetAccessInfo> GetAccessAsync(AssetActor actor)
        {
            var info = new AssetAccessInfo
            {
                IsDeveloper = actor.IsDeveloper,
                IsITStaff = actor.IsITDepartment || actor.IsDeveloper,
                IsIT = actor.IsDeveloper
            };

            if (!actor.EmployeeId.HasValue) return info;

            try
            {
                using var con = new SqlConnection(_conn.GetConnectionString());
                await con.OpenAsync();

                // The position decides the approver roles, the same way the cartridge approvals do (dbo.ApprovalRoleTitle).
                const string titleSql = @"
                    SELECT ISNULL(MAX(CASE WHEN art.ApprovalRole = 'Manager'    THEN 1 ELSE 0 END), 0),
                           ISNULL(MAX(CASE WHEN art.ApprovalRole = 'Supervisor' THEN 1 ELSE 0 END), 0),
                           COUNT(art.TitleId)
                    FROM dbo.Employee e
                    LEFT JOIN dbo.ApprovalRoleTitle art
                           ON art.IsActive = 1
                          AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position)))
                    WHERE e.EmpId = @EmpId";
                using (var cmd = new SqlCommand(titleSql, con))
                {
                    cmd.Parameters.AddWithValue("@EmpId", actor.EmployeeId.Value);
                    using var r = await cmd.ExecuteReaderAsync();
                    if (await r.ReadAsync())
                    {
                        bool isManagerTitle = Convert.ToInt32(r.GetValue(0)) == 1;
                        bool isSupervisorTitle = Convert.ToInt32(r.GetValue(1)) == 1;
                        bool anyApproverTitle = Convert.ToInt32(r.GetValue(2)) > 0;
                        info.IsManager = isManagerTitle;
                        info.IsSupervisor = anyApproverTitle;
                        info.IsIT = actor.IsDeveloper || (actor.IsITDepartment && isSupervisorTitle);
                        info.IsITManager = actor.IsITDepartment && isManagerTitle;
                        info.IsITSecretary = actor.IsITDepartment && IsSecretaryPosition(actor.Position);
                    }
                }

                // Materials Section employees who hold an approver title (any role) sign the Materials step.
                const string materialsSql = @"
                    SELECT CASE WHEN EXISTS (
                        SELECT 1 FROM dbo.Employee e
                        JOIN dbo.Department d ON d.DeptId = e.DeptId AND d.Name = 'Materials Section'
                        JOIN dbo.ApprovalRoleTitle art
                          ON art.IsActive = 1
                         AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position)))
                        WHERE e.EmpId = @EmpId AND ISNULL(e.Active, 1) = 1) THEN 1 ELSE 0 END";
                using (var mat = new SqlCommand(materialsSql, con))
                {
                    mat.Parameters.AddWithValue("@EmpId", actor.EmployeeId.Value);
                    info.IsMaterials = Convert.ToInt32(await mat.ExecuteScalarAsync()) == 1;
                }

                string compSql = $@"
                    SELECT TOP 1 a.IsDelegate
                    FROM dbo.AssetApprover a
                    WHERE a.ApprovalRole = 'Comptroller' AND a.EmpId = @EmpId AND {ApproverActivePredicate}
                    ORDER BY a.IsDelegate ASC";
                using (var cmd = new SqlCommand(compSql, con))
                {
                    cmd.Parameters.AddWithValue("@EmpId", actor.EmployeeId.Value);
                    var v = await cmd.ExecuteScalarAsync();
                    if (v != null && v != DBNull.Value)
                    {
                        info.IsComptroller = true;
                        info.IsComptrollerDelegate = Convert.ToBoolean(v);
                    }
                }

                if (info.IsComptrollerDelegate)
                {
                    string primarySql = $@"
                        SELECT TOP 1 a.EmpId FROM dbo.AssetApprover a
                        WHERE a.ApprovalRole = 'Comptroller' AND a.IsDelegate = 0 AND {ApproverActivePredicate}";
                    using var cmd = new SqlCommand(primarySql, con);
                    var v = await cmd.ExecuteScalarAsync();
                    if (v != null && v != DBNull.Value) info.ComptrollerPrimaryEmpId = Convert.ToInt32(v);
                }
            }
            catch (Exception ex)
            {
                // Fail closed: an access lookup error must not grant approver rights.
                _logger.LogError(ex, "[AssetRequest] Access lookup failed for user {UserId}", actor.UserId);
            }

            return info;
        }

        // ── Queues ───────────────────────────────────────────────────────────

        /// <summary>The IT Secretary is an IT department employee whose position is Secretary.</summary>
        private static bool IsSecretaryPosition(string? position) =>
            string.Equals((position ?? string.Empty).Trim(), "Secretary", StringComparison.OrdinalIgnoreCase);

        /// <summary>WHERE fragment for one role's pending queue. Parameters are added by the caller.</summary>
        private static string QueueWhere(string role, bool seeAll, bool itManager) => role switch
        {
            AssetRole.Supervisor => seeAll
                ? "r.Status = 'PendingSupervisor'"
                : "r.Status = 'PendingSupervisor' AND r.ComId = @ComId AND r.BranchId = @BranchId AND r.DepartmentId = @DeptId AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)",
            AssetRole.IT => "r.Status = 'PendingIT' AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)",
            // A department Manager sees their own department's requests; a Manager in the IT department sees all of them.
            AssetRole.Manager => seeAll
                ? "r.Status = 'PendingManager'"
                : itManager
                    ? "r.Status = 'PendingManager' AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)"
                    : "r.Status = 'PendingManager' AND r.ComId = @ComId AND r.BranchId = @BranchId AND r.DepartmentId = @DeptId AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)",
            AssetRole.ITManager => "r.Status = 'PendingITManager' AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)",
            AssetRole.ITSecretary => "r.Status = 'PendingITSecretary' AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)",
            AssetRole.Materials => "r.Status = 'PendingMaterials' AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)",
            AssetRole.Comptroller => "r.Status = 'PendingComptroller' AND ISNULL(r.RequesterEmpId, 0) <> ISNULL(@EmpId, -1)",
            _ => "1 = 0"
        };

        private static void AddActorParams(SqlCommand cmd, AssetActor actor)
        {
            cmd.Parameters.AddWithValue("@EmpId",   (object?)actor.EmployeeId   ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ComId",   (object?)actor.CompanyId    ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@BranchId",(object?)actor.BranchId     ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@DeptId",  (object?)actor.DepartmentId ?? DBNull.Value);
        }

        public async Task<(int PendingSupervisor, int PendingIT, int PendingManager, int PendingComptroller)> GetPendingCountsAsync(
            AssetActor actor, AssetAccessInfo access)
        {
            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();

            async Task<int> CountRole(string role)
            {
                if (!access.CanUse(role)) return 0;
                string sql = $"SELECT COUNT(*) FROM dbo.AssetRequest r WHERE {QueueWhere(role, actor.IsDeveloper, access.IsITManager)}";
                using var cmd = new SqlCommand(sql, con);
                AddActorParams(cmd, actor);
                return Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }

            int sup  = await CountRole(AssetRole.Supervisor);
            int it   = await CountRole(AssetRole.IT);
            int mgr  = await CountRole(AssetRole.Manager);
            int comp = await CountRole(AssetRole.Comptroller);
            return (sup, it, mgr, comp);
        }

        public async Task<int> GetQueueCountAsync(string role, AssetActor actor, AssetAccessInfo access)
        {
            if (!access.CanUse(role)) return 0;
            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            string sql = $"SELECT COUNT(*) FROM dbo.AssetRequest r WHERE {QueueWhere(role, actor.IsDeveloper, access.IsITManager)}";
            using var cmd = new SqlCommand(sql, con);
            AddActorParams(cmd, actor);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync());
        }

        public async Task<List<AssetRequestViewModel>> GetQueueAsync(string role, AssetActor actor, AssetAccessInfo access)
        {
            if (!access.CanUse(role)) return new List<AssetRequestViewModel>();

            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            string sql = RequestSelect(await HasAdColumnsAsync(con)) + $" WHERE {QueueWhere(role, actor.IsDeveloper, access.IsITManager)} ORDER BY r.CreatedDate ASC";
            var list = await ReadRequestsAsync(con, sql, cmd => AddActorParams(cmd, actor));
            await LoadChildrenAsync(con, list, includeSignatures: false);
            return list;
        }

        // ── Detail ───────────────────────────────────────────────────────────

        public async Task<AssetRequestViewModel?> GetByIdAsync(int assetRequestId, bool includeSignatures)
        {
            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            string sql = RequestSelect(await HasAdColumnsAsync(con)) + " WHERE r.AssetRequestId = @Id";
            var list = await ReadRequestsAsync(con, sql, cmd => cmd.Parameters.AddWithValue("@Id", assetRequestId));
            if (list.Count == 0) return null;
            await LoadChildrenAsync(con, list, includeSignatures);
            return list[0];
        }

        public async Task<List<AssetLookupOption>> GetConditionsAsync()
        {
            var list = new List<AssetLookupOption>();
            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            using var cmd = new SqlCommand("SELECT ConditionID, ConditionName FROM dbo.Condition ORDER BY ConditionName", con);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                list.Add(new AssetLookupOption { Id = r.GetInt32(0), Name = r.GetString(1) });
            return list;
        }

        // ── History ──────────────────────────────────────────────────────────

        public async Task<(List<AssetRequestViewModel> Items, int TotalCount)> GetHistoryAsync(
            AssetActor actor, AssetAccessInfo access, string? search, string? status, int page, int pageSize)
        {
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 20;

            const string scope = @"
                (@SeeAll = 1
                 OR r.RequesterEmpId = ISNULL(@EmpId, -1)
                 OR (@IsApprover = 1 AND r.ComId = @ComId AND r.BranchId = @BranchId AND r.DepartmentId = @DeptId)
                 OR EXISTS (SELECT 1 FROM dbo.AssetRequestApproval p
                            WHERE p.AssetRequestId = r.AssetRequestId AND p.ApproverUserId = @UserId))";

            string FiltersFor(bool ad) => $@"
                AND (@Status IS NULL OR r.Status = @Status)
                AND (@Search IS NULL
                     OR r.RequestNumber LIKE @Like
                     OR {(ad ? "COALESCE(e.Name, r.RequesterName)" : "e.Name")} LIKE @Like
                     OR d.Name LIKE @Like
                     OR EXISTS (SELECT 1 FROM dbo.AssetRequestItem i
                                WHERE i.AssetRequestId = r.AssetRequestId
                                  AND (i.RequestedDescription LIKE @Like OR i.DecidedDescription LIKE @Like
                                       OR i.RequestedModel LIKE @Like OR i.DecidedModel LIKE @Like)))";

            void AddParams(SqlCommand cmd)
            {
                AddActorParams(cmd, actor);
                cmd.Parameters.AddWithValue("@UserId",    actor.UserId);
                cmd.Parameters.AddWithValue("@SeeAll",    access.SeesAll ? 1 : 0);
                cmd.Parameters.AddWithValue("@IsApprover", access.IsSupervisor || access.IsManager ? 1 : 0);
                cmd.Parameters.AddWithValue("@Status",    string.IsNullOrWhiteSpace(status) ? DBNull.Value : status!.Trim());
                string? s = string.IsNullOrWhiteSpace(search) ? null : search!.Trim();
                cmd.Parameters.AddWithValue("@Search", (object?)s ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@Like", s == null ? DBNull.Value : "%" + EscapeLike(s) + "%");
            }

            const string fromJoin = @"
                FROM dbo.AssetRequest r
                LEFT JOIN dbo.Employee e ON e.EmpId = r.RequesterEmpId
                LEFT JOIN dbo.Department d ON d.DeptId = r.DepartmentId";

            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            bool adColumns = await HasAdColumnsAsync(con);
            string filters = FiltersFor(adColumns);

            int total;
            using (var cmd = new SqlCommand($"SELECT COUNT(*) {fromJoin} WHERE {scope} {filters}", con))
            {
                AddParams(cmd);
                total = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            }

            string sql = RequestSelect(adColumns) + $" WHERE {scope} {filters} ORDER BY r.CreatedDate DESC " +
                         "OFFSET @Offset ROWS FETCH NEXT @PageSize ROWS ONLY";

            var list = await ReadRequestsAsync(con, sql, cmd =>
            {
                AddParams(cmd);
                cmd.Parameters.AddWithValue("@Offset", (page - 1) * pageSize);
                cmd.Parameters.AddWithValue("@PageSize", pageSize);
            });
            await LoadChildrenAsync(con, list, includeSignatures: false);
            return (list, total);
        }

        private static string EscapeLike(string s) =>
            s.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");

        // ── IT decision ──────────────────────────────────────────────────────

        public async Task<AssetStepResult> SaveItDecisionAsync(AssetItDecisionInput input, AssetActor actor, AssetAccessInfo access)
        {
            bool secretary = string.Equals(input.Role, AssetRole.ITSecretary, StringComparison.OrdinalIgnoreCase);
            string expected = secretary ? AssetRequestStatus.PendingITSecretary : AssetRequestStatus.PendingIT;
            if (!access.CanUse(secretary ? AssetRole.ITSecretary : AssetRole.IT))
                return AssetStepResult.Fail(secretary
                    ? "You do not have permission to decide the item as IT Secretary."
                    : "You do not have permission to review asset requests as IT.");

            // The e-signature is mandatory: without it the request cannot go to the next stage.
            if (string.IsNullOrWhiteSpace(input.SignatureData))
                return AssetStepResult.Fail("Your e-signature is required. Sign the review before sending it for approval.");
            if (input.SignatureData.Length > MaxSignatureChars)
                return AssetStepResult.Fail("The signature file is too large. Maximum size is 5 MB.");
            if (!input.SignatureData.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return AssetStepResult.Fail("The signature was not in a valid format.");
            string itSigSource = string.Equals(input.SignatureSource, "upload", StringComparison.OrdinalIgnoreCase) ? "upload" : "draw";
            if (!await SupportsApprovalChainAsync())
                return AssetStepResult.Fail("IT e-signatures are not switched on yet. Ask the database administrator to run Migration_AssetRequest_AddSupervisorStep.sql, Migration_AssetRequest_ITManagerStep.sql and Migration_AssetRequest_MaterialsAndSecretary.sql.");

            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            using var tx = con.BeginTransaction(IsolationLevel.ReadCommitted);

            try
            {
                var header = await LoadHeaderAsync(con, tx, input.AssetRequestId);
                if (header == null) return AssetStepResult.Fail("The request was not found.");
                if (header.Status != expected)
                    return AssetStepResult.Fail(secretary
                        ? "This request is no longer waiting for the IT Secretary's decision."
                        : "This request is no longer waiting for IT review.");
                if (IsOwnRequest(actor, header.RequesterEmpId))
                    return AssetStepResult.Fail("You cannot review your own request.");

                // The Manager signs before IT. A request from a non-Manager without a Manager approval waits at the Manager
                // step. Requests filed before the Manager step moved in front of IT are moved there by
                // Migration_AssetRequest_ManagerBeforeIT.sql.
                if (!header.RequesterIsManager && !await HasSignedAsync(con, tx, input.AssetRequestId, "Manager"))
                    return AssetStepResult.Fail("The Manager must approve this request before IT can review it.");

                // Existing lines of this request, so a posted id cannot touch another request's rows.
                var lines = new List<(int Id, string Desc, int Qty)>();
                using (var cmd = new SqlCommand(
                    "SELECT AssetRequestItemId, RequestedDescription, RequestedQuantity FROM dbo.AssetRequestItem WHERE AssetRequestId = @Id ORDER BY AssetRequestItemId", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync()) lines.Add((r.GetInt32(0), r.GetString(1), r.GetInt32(2)));
                }
                if (lines.Count == 0) return AssetStepResult.Fail("This request has no items.");

                bool isReplacement = string.Equals(header.RequestType, "Replacement", StringComparison.OrdinalIgnoreCase);

                // A replacement can cover several assets. Each one is assessed on its own: condition, recommendation and findings.
                // The request-level fields are still accepted for a single asset, for scripts and older pages.
                var assessments = new List<(int ItemId, int? ConditionId, string Findings, string Recommendation)>();
                if (isReplacement && !secretary)
                {
                    for (int n = 0; n < lines.Count; n++)
                    {
                        var posted = input.Items.FirstOrDefault(i => i.AssetRequestItemId == lines[n].Id);
                        string which = lines.Count > 1 ? $"Asset {n + 1}: " : string.Empty;
                        string? rec = (!string.IsNullOrWhiteSpace(posted?.Recommendation) ? posted!.Recommendation : input.Recommendation)?.Trim().ToUpperInvariant();
                        string? findings = !string.IsNullOrWhiteSpace(posted?.Findings) ? posted!.Findings : input.Findings;
                        int? condition = posted?.ConditionId ?? input.ConditionId;
                        if (rec is not ("REPLACE" or "REPAIR" or "RETAIN"))
                            return AssetStepResult.Fail(which + "Select an assessment recommendation (Replace, Repair or Retain).");
                        if (string.IsNullOrWhiteSpace(findings))
                            return AssetStepResult.Fail(which + "Enter your assessment findings for the existing asset.");
                        assessments.Add((lines[n].Id, condition, findings.Trim(), rec));
                    }
                }

                foreach (var line in lines)
                {
                    var posted = input.Items.FirstOrDefault(i => i.AssetRequestItemId == line.Id);
                    string desc = !string.IsNullOrWhiteSpace(posted?.DecidedDescription) ? posted!.DecidedDescription!.Trim() : line.Desc;
                    int qty = posted?.DecidedQuantity is > 0 ? posted.DecidedQuantity!.Value : line.Qty;
                    decimal? amount = posted?.DecidedAmount;
                    if (amount < 0) return AssetStepResult.Fail("The estimated amount cannot be negative.");
                    if (desc.Length > 400) return AssetStepResult.Fail("An item description is too long (400 characters maximum).");
                    string? model = string.IsNullOrWhiteSpace(posted?.DecidedModel) ? null : posted!.DecidedModel!.Trim();
                    if (model != null && model.Length > 500) return AssetStepResult.Fail("A model value is too long (500 characters maximum).");

                    using var upd = new SqlCommand(@"
                        UPDATE dbo.AssetRequestItem
                        SET DecidedDescription = @Desc, DecidedModel = @Model, DecidedQuantity = @Qty,
                            DecidedAmount = @Amount, DecidedByUserId = @UserId, DecidedAt = SYSUTCDATETIME()
                        WHERE AssetRequestItemId = @ItemId AND AssetRequestId = @ReqId", con, tx);
                    upd.Parameters.AddWithValue("@Desc", desc);
                    upd.Parameters.AddWithValue("@Model", (object?)model ?? DBNull.Value);
                    upd.Parameters.AddWithValue("@Qty", qty);
                    upd.Parameters.AddWithValue("@Amount", (object?)amount ?? DBNull.Value);
                    upd.Parameters.AddWithValue("@UserId", actor.UserId);
                    upd.Parameters.AddWithValue("@ItemId", line.Id);
                    upd.Parameters.AddWithValue("@ReqId", input.AssetRequestId);
                    await upd.ExecuteNonQueryAsync();
                }

                foreach (var a in assessments)
                {
                    using var ins = new SqlCommand(@"
                        INSERT INTO dbo.AssetRequestAssessment
                            (AssetRequestId, AssetRequestItemId, ConditionId, Findings, Recommendation, AssessedByUserId)
                        VALUES (@ReqId, @ItemId, @ConditionId, @Findings, @Rec, @UserId)", con, tx);
                    ins.Parameters.AddWithValue("@ReqId", input.AssetRequestId);
                    ins.Parameters.AddWithValue("@ItemId", a.ItemId);
                    ins.Parameters.AddWithValue("@ConditionId", (object?)a.ConditionId ?? DBNull.Value);
                    ins.Parameters.AddWithValue("@Findings", a.Findings);
                    ins.Parameters.AddWithValue("@Rec", a.Recommendation);
                    ins.Parameters.AddWithValue("@UserId", actor.UserId);
                    await ins.ExecuteNonQueryAsync();
                }

                // The IT signature, stored as step 3 of the approval trail (Supervisor 1, Manager 2, IT 3, Comptroller 4).
                using (var sig = new SqlCommand(@"
                    INSERT INTO dbo.AssetRequestApproval
                        (AssetRequestId, StepOrder, ApprovalRole, Decision, ApproverUserId, ApproverEmpId, DecidedAt, IpAddress,
                         SignatureData, SignatureSource, SignatureFileName, SignerPosition, SignerCompany, SignerBranch)
                    VALUES (@Id, @Step, @Role, 'Approved', @UserId, @EmpId, SYSUTCDATETIME(), @Ip,
                            @SigData, @SigSource, @SigFile, @SignerPos, @SignerCom, @SignerBranch)", con, tx))
                {
                    sig.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    sig.Parameters.AddWithValue("@Step", secretary ? AssetStep.ITSecretary : AssetStep.IT);
                    sig.Parameters.AddWithValue("@Role", secretary ? "ITSecretary" : "IT");
                    sig.Parameters.AddWithValue("@UserId", actor.UserId);
                    sig.Parameters.AddWithValue("@EmpId", (object?)actor.EmployeeId ?? DBNull.Value);
                    sig.Parameters.AddWithValue("@Ip", (object?)Truncate(actor.IpAddress, 45) ?? DBNull.Value);
                    sig.Parameters.Add("@SigData", SqlDbType.NVarChar, -1).Value = input.SignatureData;
                    sig.Parameters.AddWithValue("@SigSource", itSigSource);
                    sig.Parameters.AddWithValue("@SigFile", string.IsNullOrWhiteSpace(input.SignatureFileName) ? DBNull.Value : Truncate(input.SignatureFileName!.Trim(), 255));
                    sig.Parameters.AddWithValue("@SignerPos", (object?)Truncate(actor.Position, 100) ?? DBNull.Value);
                    sig.Parameters.AddWithValue("@SignerCom", (object?)Truncate(actor.CompanyName, 100) ?? DBNull.Value);
                    sig.Parameters.AddWithValue("@SignerBranch", (object?)Truncate(actor.BranchName, 100) ?? DBNull.Value);
                    await sig.ExecuteNonQueryAsync();
                }

                // IT review is followed by the IT Manager, then the Comptroller. The Manager has already signed (checked above),
                // or the requester is a Manager, whose Manager step is skipped. A requester who is an IT Manager skips the
                // IT Manager step.
                string next = secretary
                    ? AssetRequestStatus.PendingIT
                    : header.RequesterIsITManager ? AssetRequestStatus.PendingComptroller : AssetRequestStatus.PendingITManager;
                if (next == AssetRequestStatus.PendingITManager)
                    await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, AssetStep.ITManager, "ITManager");
                else if (next == AssetRequestStatus.PendingComptroller)
                    await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, AssetStep.Comptroller, "Comptroller");

                using (var upd = new SqlCommand(@"
                    UPDATE dbo.AssetRequest SET Status = @Next, ModifiedDate = SYSUTCDATETIME()
                    WHERE AssetRequestId = @Id AND Status = @Expected", con, tx))
                {
                    upd.Parameters.AddWithValue("@Next", next);
                    upd.Parameters.AddWithValue("@Expected", expected);
                    upd.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    if (await upd.ExecuteNonQueryAsync() == 0)
                    {
                        tx.Rollback();
                        return AssetStepResult.Fail("This request was already processed by someone else.");
                    }
                }

                tx.Commit();
                return new AssetStepResult
                {
                    Success = true,
                    AssetRequestId = input.AssetRequestId,
                    RequestNumber = header.RequestNumber,
                    NewStatus = next,
                    RequesterEmpId = header.RequesterEmpId
                };
            }
            catch (Exception ex)
            {
                TryRollback(tx);
                _logger.LogError(ex, "[AssetRequest] IT decision failed for request {Id}", input.AssetRequestId);
                return AssetStepResult.Fail("Could not save the IT review. Please try again.");
            }
        }

        // ── Approve ──────────────────────────────────────────────────────────

        public async Task<AssetStepResult> ApproveAsync(AssetApproveInput input, AssetActor actor, AssetAccessInfo access)
        {
            string role = (input.Role ?? string.Empty).ToLowerInvariant();
            if (role is not (AssetRole.Supervisor or AssetRole.Manager or AssetRole.ITManager or AssetRole.Comptroller or AssetRole.Materials))
                return AssetStepResult.Fail("Unknown approval step.");
            if (!access.CanUse(role))
                return AssetStepResult.Fail("You do not have permission to approve at this step.");

            if (string.IsNullOrWhiteSpace(input.SignatureData))
                return AssetStepResult.Fail("A signature is required to approve this request.");
            if (input.SignatureData.Length > MaxSignatureChars)
                return AssetStepResult.Fail("The signature file is too large. Maximum size is 5 MB.");
            if (!input.SignatureData.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return AssetStepResult.Fail("The signature was not in a valid format.");
            string source = string.Equals(input.SignatureSource, "upload", StringComparison.OrdinalIgnoreCase) ? "upload" : "draw";

            // The Materials step records one purchase request (PR) number for the whole request.
            string? purchaseRequest = null;
            if (role == AssetRole.Materials)
            {
                purchaseRequest = (input.PurchaseRequestNo ?? string.Empty).Trim();
                if (purchaseRequest.Length == 0)
                    return AssetStepResult.Fail("Enter the purchase request (PR) number for this request.");
                if (purchaseRequest.Length > 50)
                    return AssetStepResult.Fail("The PR number is too long (50 characters maximum).");
            }

            string expected = AssetRole.StatusFor(role)!;
            string roleName = AssetStep.RoleName(role);
            int step        = AssetStep.Order(roleName);

            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            using var tx = con.BeginTransaction(IsolationLevel.ReadCommitted);

            try
            {
                var header = await LoadHeaderAsync(con, tx, input.AssetRequestId);
                if (header == null) return AssetStepResult.Fail("The request was not found.");
                if (header.Status != expected)
                    return AssetStepResult.Fail("This request is no longer waiting for your approval. It may already have been actioned.");
                if (IsOwnRequest(actor, header.RequesterEmpId))
                    return AssetStepResult.Fail("You cannot approve your own request.");

                // The Manager step needs a different person from the Supervisor step.
                if (role == AssetRole.Manager && await SignedByAsync(con, tx, input.AssetRequestId, "Supervisor", actor.UserId))
                    return AssetStepResult.Fail("You signed the Supervisor step of this request. The Manager step needs a different person.");
                // The IT Manager step needs a different person from the IT review.
                if (role == AssetRole.ITManager && await SignedByAsync(con, tx, input.AssetRequestId, "IT", actor.UserId))
                    return AssetStepResult.Fail("You signed the IT review of this request. The IT Manager step needs a different person.");
                if (role == AssetRole.Supervisor && !actor.IsDeveloper && !InManagerScope(actor, header))
                    return AssetStepResult.Fail("This request belongs to a different department.");
                // A department Manager signs for their own department; a Manager in the IT department may sign any request.
                if (role == AssetRole.Manager && !actor.IsDeveloper && !access.IsITManager && !InManagerScope(actor, header))
                    return AssetStepResult.Fail("This request belongs to a different department.");

                await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, step, roleName);

                // Supervisor -> Manager -> IT -> IT Manager -> Comptroller. A Manager's own request has no Manager step, and
                // an IT Manager's own request has no IT Manager step. A request that IT had already signed before the IT
                // Manager step existed (filed under the old order) goes from the Manager to the IT Manager, so the IT Manager
                // still signs it. The IT Manager signs a request only after the IT review.
                string next = role switch
                {
                    AssetRole.Supervisor => header.RequesterIsManager ? AssetRequestStatus.PendingITSecretary : AssetRequestStatus.PendingManager,
                    AssetRole.Manager    => await HasSignedAsync(con, tx, input.AssetRequestId, "IT")
                                                ? (header.RequesterIsITManager ? AssetRequestStatus.PendingComptroller : AssetRequestStatus.PendingITManager)
                                                : AssetRequestStatus.PendingITSecretary,
                    AssetRole.ITManager  => AssetRequestStatus.PendingComptroller,
                    AssetRole.Comptroller => AssetRequestStatus.PendingMaterials,
                    AssetRole.Materials  => AssetRequestStatus.Approved,
                    _                    => AssetRequestStatus.Approved
                };
                if (next == AssetRequestStatus.PendingManager)
                    await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, AssetStep.Manager, "Manager");
                else if (next == AssetRequestStatus.PendingITManager)
                    await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, AssetStep.ITManager, "ITManager");
                else if (next == AssetRequestStatus.PendingMaterials)
                    await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, AssetStep.Materials, "Materials");
                else if (next == AssetRequestStatus.PendingComptroller)
                    await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, AssetStep.Comptroller, "Comptroller");

                int? actedFor = role == AssetRole.Comptroller && access.IsComptrollerDelegate ? access.ComptrollerPrimaryEmpId : null;

                using (var cmd = new SqlCommand(@"
                    UPDATE dbo.AssetRequestApproval
                    SET Decision = 'Approved', ApproverUserId = @UserId, ApproverEmpId = @EmpId, ActedForEmpId = @ActedFor,
                        Remarks = @Remarks, DecidedAt = SYSUTCDATETIME(), IpAddress = @Ip,
                        SignatureData = @SigData, SignatureSource = @SigSource, SignatureFileName = @SigFile,
                        SignerPosition = @SignerPos, SignerCompany = @SignerCom, SignerBranch = @SignerBranch
                    WHERE AssetRequestId = @Id AND ApprovalRole = @Role AND Decision = 'Pending'", con, tx))
                {
                    cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                    cmd.Parameters.AddWithValue("@EmpId", (object?)actor.EmployeeId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ActedFor", (object?)actedFor ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Remarks", string.IsNullOrWhiteSpace(input.Remarks) ? DBNull.Value : Truncate(input.Remarks!.Trim(), 500));
                    cmd.Parameters.AddWithValue("@Ip", (object?)Truncate(actor.IpAddress, 45) ?? DBNull.Value);
                    cmd.Parameters.Add("@SigData", SqlDbType.NVarChar, -1).Value = input.SignatureData;
                    cmd.Parameters.AddWithValue("@SigSource", source);
                    cmd.Parameters.AddWithValue("@SigFile", string.IsNullOrWhiteSpace(input.SignatureFileName) ? DBNull.Value : Truncate(input.SignatureFileName!.Trim(), 255));
                    cmd.Parameters.AddWithValue("@SignerPos", (object?)Truncate(actor.Position, 100) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SignerCom", (object?)Truncate(actor.CompanyName, 100) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SignerBranch", (object?)Truncate(actor.BranchName, 100) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    cmd.Parameters.AddWithValue("@Role", roleName);
                    if (await cmd.ExecuteNonQueryAsync() == 0)
                    {
                        tx.Rollback();
                        return AssetStepResult.Fail("This request was already signed. No changes were made.");
                    }
                }

                if (role == AssetRole.Materials)
                {
                    using var pr = new SqlCommand(@"
                        UPDATE dbo.AssetRequest
                        SET PurchaseRequestNo = @Pr, PurchaseRequestAt = SYSUTCDATETIME(), PurchaseRequestByUserId = @UserId
                        WHERE AssetRequestId = @Id AND Status = @Expected", con, tx);
                    pr.Parameters.AddWithValue("@Pr", purchaseRequest!);
                    pr.Parameters.AddWithValue("@UserId", actor.UserId);
                    pr.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    pr.Parameters.AddWithValue("@Expected", expected);
                    if (await pr.ExecuteNonQueryAsync() == 0)
                    {
                        tx.Rollback();
                        return AssetStepResult.Fail("This request was already processed by someone else.");
                    }
                }

                using (var cmd = new SqlCommand(@"
                    UPDATE dbo.AssetRequest
                    SET Status = @Next, ModifiedDate = SYSUTCDATETIME(),
                        CompletedDate = CASE WHEN @Next = 'Approved' THEN SYSUTCDATETIME() ELSE CompletedDate END
                    WHERE AssetRequestId = @Id AND Status = @Expected", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Next", next);
                    cmd.Parameters.AddWithValue("@Expected", expected);
                    cmd.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    if (await cmd.ExecuteNonQueryAsync() == 0)
                    {
                        tx.Rollback();
                        return AssetStepResult.Fail("This request was already processed by someone else.");
                    }
                }

                tx.Commit();
                return new AssetStepResult
                {
                    Success = true,
                    AssetRequestId = input.AssetRequestId,
                    RequestNumber = header.RequestNumber,
                    NewStatus = next,
                    RequesterEmpId = header.RequesterEmpId
                };
            }
            catch (Exception ex)
            {
                TryRollback(tx);
                _logger.LogError(ex, "[AssetRequest] Approve failed for request {Id}", input.AssetRequestId);
                return AssetStepResult.Fail("Could not save your approval. Please try again.");
            }
        }

        // ── Reject ───────────────────────────────────────────────────────────

        public async Task<AssetStepResult> RejectAsync(AssetRejectInput input, AssetActor actor, AssetAccessInfo access)
        {
            string role = (input.Role ?? string.Empty).ToLowerInvariant();
            string? expected = AssetRole.StatusFor(role);
            if (expected == null) return AssetStepResult.Fail("Unknown approval step.");
            if (!access.CanUse(role))
                return AssetStepResult.Fail("You do not have permission to reject at this step.");
            if (string.IsNullOrWhiteSpace(input.Reason))
                return AssetStepResult.Fail("Enter a reason for rejecting this request.");
            string reason = Truncate(input.Reason!.Trim(), 500)!;

            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            using var tx = con.BeginTransaction(IsolationLevel.ReadCommitted);

            try
            {
                var header = await LoadHeaderAsync(con, tx, input.AssetRequestId);
                if (header == null) return AssetStepResult.Fail("The request was not found.");
                if (header.Status != expected)
                    return AssetStepResult.Fail("This request is no longer waiting at your step.");
                if (IsOwnRequest(actor, header.RequesterEmpId))
                    return AssetStepResult.Fail("You cannot reject your own request. Use the Systems Portal to cancel it.");
                if (role == AssetRole.Supervisor && !actor.IsDeveloper && !InManagerScope(actor, header))
                    return AssetStepResult.Fail("This request belongs to a different department.");
                // A department Manager signs for their own department; a Manager in the IT department may sign any request.
                if (role == AssetRole.Manager && !actor.IsDeveloper && !access.IsITManager && !InManagerScope(actor, header))
                    return AssetStepResult.Fail("This request belongs to a different department.");

                if (role != AssetRole.IT)
                {
                    string roleName = AssetStep.RoleName(role);
                    int step = AssetStep.Order(roleName);
                    await EnsureApprovalRowAsync(con, tx, input.AssetRequestId, step, roleName);

                    int? actedFor = role == AssetRole.Comptroller && access.IsComptrollerDelegate ? access.ComptrollerPrimaryEmpId : null;
                    using var cmd = new SqlCommand(@"
                        UPDATE dbo.AssetRequestApproval
                        SET Decision = 'Rejected', ApproverUserId = @UserId, ApproverEmpId = @EmpId, ActedForEmpId = @ActedFor,
                            Remarks = @Reason, DecidedAt = SYSUTCDATETIME(), IpAddress = @Ip,
                            SignerPosition = @SignerPos, SignerCompany = @SignerCom, SignerBranch = @SignerBranch
                        WHERE AssetRequestId = @Id AND ApprovalRole = @Role AND Decision = 'Pending'", con, tx);
                    cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                    cmd.Parameters.AddWithValue("@EmpId", (object?)actor.EmployeeId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ActedFor", (object?)actedFor ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Reason", reason);
                    cmd.Parameters.AddWithValue("@Ip", (object?)Truncate(actor.IpAddress, 45) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SignerPos", (object?)Truncate(actor.Position, 100) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SignerCom", (object?)Truncate(actor.CompanyName, 100) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SignerBranch", (object?)Truncate(actor.BranchName, 100) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    cmd.Parameters.AddWithValue("@Role", roleName);
                    if (await cmd.ExecuteNonQueryAsync() == 0)
                    {
                        tx.Rollback();
                        return AssetStepResult.Fail("This request was already actioned. No changes were made.");
                    }
                }

                using (var cmd = new SqlCommand(@"
                    UPDATE dbo.AssetRequest
                    SET Status = 'Rejected', RejectionReason = @Reason,
                        ModifiedDate = SYSUTCDATETIME(), CompletedDate = SYSUTCDATETIME()
                    WHERE AssetRequestId = @Id AND Status = @Expected", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Reason", reason);
                    cmd.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    cmd.Parameters.AddWithValue("@Expected", expected);
                    if (await cmd.ExecuteNonQueryAsync() == 0)
                    {
                        tx.Rollback();
                        return AssetStepResult.Fail("This request was already processed by someone else.");
                    }
                }

                tx.Commit();
                return new AssetStepResult
                {
                    Success = true,
                    AssetRequestId = input.AssetRequestId,
                    RequestNumber = header.RequestNumber,
                    NewStatus = AssetRequestStatus.Rejected,
                    RequesterEmpId = header.RequesterEmpId
                };
            }
            catch (Exception ex)
            {
                TryRollback(tx);
                _logger.LogError(ex, "[AssetRequest] Reject failed for request {Id}", input.AssetRequestId);
                return AssetStepResult.Fail("Could not reject the request. Please try again.");
            }
        }

        // ── Notification recipients ──────────────────────────────────────────

        public async Task<List<int>> GetRoleUserIdsAsync(string role, int comId, int branchId, int departmentId)
        {
            string sql;
            switch (role)
            {
                case AssetRole.ITStaff:
                    // Everyone in the IT department: they work in Asset Management.
                    sql = @"
                        SELECT DISTINCT u.UserId
                        FROM dbo.[User] u
                        JOIN dbo.Employee e   ON e.EmpId = u.EmpId
                        JOIN dbo.Department d ON d.DeptId = e.DeptId
                        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                          AND (d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')";
                    break;
                case AssetRole.Supervisor:
                    // Anyone who holds an approver title in the requester's company, branch and department.
                    sql = @"
                        SELECT DISTINCT u.UserId
                        FROM dbo.[User] u
                        JOIN dbo.Employee e ON e.EmpId = u.EmpId
                        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                          AND e.ComId = @ComId AND e.BranchId = @BranchId AND e.DeptId = @DeptId
                          AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                                      WHERE art.IsActive = 1
                                        AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))";
                    break;
                case AssetRole.IT:
                    // Supervisors in the IT department.
                    sql = @"
                        SELECT DISTINCT u.UserId
                        FROM dbo.[User] u
                        JOIN dbo.Employee e   ON e.EmpId = u.EmpId
                        JOIN dbo.Department d ON d.DeptId = e.DeptId
                        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                          AND (d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')
                          AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                                      WHERE art.IsActive = 1 AND art.ApprovalRole = 'Supervisor'
                                        AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))";
                    break;
                case AssetRole.ITSecretary:
                    // Everyone in the IT department whose position is Secretary.
                    sql = @"
                        SELECT DISTINCT u.UserId
                        FROM dbo.[User] u
                        JOIN dbo.Employee e   ON e.EmpId = u.EmpId
                        JOIN dbo.Department d ON d.DeptId = e.DeptId
                        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                          AND (d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')
                          AND UPPER(LTRIM(RTRIM(e.Position))) = 'SECRETARY'";
                    break;
                case AssetRole.Materials:
                    // Materials Section employees who hold an approver title.
                    sql = @"
                        SELECT DISTINCT u.UserId
                        FROM dbo.[User] u
                        JOIN dbo.Employee e   ON e.EmpId = u.EmpId
                        JOIN dbo.Department d ON d.DeptId = e.DeptId
                        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                          AND d.Name = 'Materials Section'
                          AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                                      WHERE art.IsActive = 1
                                        AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))";
                    break;
                case AssetRole.ITManager:
                    // Managers in the IT department (the IT Manager signs after the IT review).
                    sql = @"
                        SELECT DISTINCT u.UserId
                        FROM dbo.[User] u
                        JOIN dbo.Employee e   ON e.EmpId = u.EmpId
                        JOIN dbo.Department d ON d.DeptId = e.DeptId
                        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                          AND (d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')
                          AND EXISTS (SELECT 1 FROM dbo.ApprovalRoleTitle art
                                      WHERE art.IsActive = 1 AND art.ApprovalRole = 'Manager'
                                        AND UPPER(LTRIM(RTRIM(art.PositionTitle))) = UPPER(LTRIM(RTRIM(e.Position))))";
                    break;
                case AssetRole.Manager:
                    // The requester's department Managers, and the Managers of the IT department.
                    sql = $@"
                        SELECT DISTINCT u.UserId
                        FROM dbo.[User] u
                        JOIN dbo.Employee e   ON e.EmpId = u.EmpId
                        LEFT JOIN dbo.Department d ON d.DeptId = e.DeptId
                        WHERE ISNULL(u.IsActive, 1) = 1 AND ISNULL(e.Active, 1) = 1
                          AND {string.Format(ManagerPositionPredicate, "e.Position")}
                          AND ((e.ComId = @ComId AND e.BranchId = @BranchId AND e.DeptId = @DeptId)
                               OR d.Name LIKE '%Information Technology%' OR d.Name = 'IT' OR d.Name LIKE 'IT %')";
                    break;
                case AssetRole.Comptroller:
                    sql = $@"
                        SELECT DISTINCT u.UserId
                        FROM dbo.AssetApprover a
                        JOIN dbo.[User] u ON u.EmpId = a.EmpId
                        WHERE a.ApprovalRole = 'Comptroller' AND {ApproverActivePredicate}
                          AND ISNULL(u.IsActive, 1) = 1";
                    break;
                default:
                    return new List<int>();
            }

            var ids = new List<int>();
            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            using var cmd = new SqlCommand(sql, con);
            cmd.Parameters.AddWithValue("@ComId", comId);
            cmd.Parameters.AddWithValue("@BranchId", branchId);
            cmd.Parameters.AddWithValue("@DeptId", departmentId);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) ids.Add(r.GetInt32(0));
            return ids;
        }

        public async Task<int?> GetUserIdForEmployeeAsync(int employeeId)
        {
            using var con = new SqlConnection(_conn.GetConnectionString());
            await con.OpenAsync();
            using var cmd = new SqlCommand(
                "SELECT TOP 1 UserId FROM dbo.[User] WHERE EmpId = @EmpId AND ISNULL(IsActive, 1) = 1 ORDER BY UserId", con);
            cmd.Parameters.AddWithValue("@EmpId", employeeId);
            var v = await cmd.ExecuteScalarAsync();
            return v == null || v == DBNull.Value ? null : Convert.ToInt32(v);
        }

        // ── Shared helpers ───────────────────────────────────────────────────

        private sealed class RequestHeader
        {
            public string Status { get; set; } = string.Empty;
            public string RequestType { get; set; } = string.Empty;
            public string RequestNumber { get; set; } = string.Empty;
            public int? RequesterEmpId { get; set; }
            public int ComId { get; set; }
            public int BranchId { get; set; }
            public int DepartmentId { get; set; }
            public bool RequesterIsManager { get; set; }
            /// <summary>The requester is a Manager in the IT department. Their request skips the IT Manager step.</summary>
            public bool RequesterIsITManager { get; set; }
        }

        /// <summary>Loads and row-locks the request header inside the caller's transaction.</summary>
        private static async Task<RequestHeader?> LoadHeaderAsync(SqlConnection con, SqlTransaction tx, int id)
        {
            string sql = $@"
                SELECT r.Status, r.RequestType, r.RequestNumber, r.RequesterEmpId, r.ComId, r.BranchId, r.DepartmentId,
                       CASE WHEN {string.Format(ManagerPositionPredicate, "e.Position")} THEN 1 ELSE 0 END,
                       CASE WHEN {string.Format(ManagerPositionPredicate, "e.Position")}
                             AND (rd.Name LIKE '%Information Technology%' OR rd.Name = 'IT' OR rd.Name LIKE 'IT %')
                            THEN 1 ELSE 0 END
                FROM dbo.AssetRequest r WITH (UPDLOCK, ROWLOCK)
                LEFT JOIN dbo.Employee e ON e.EmpId = r.RequesterEmpId
                LEFT JOIN dbo.Department rd ON rd.DeptId = e.DeptId
                WHERE r.AssetRequestId = @Id";
            using var cmd = new SqlCommand(sql, con, tx);
            cmd.Parameters.AddWithValue("@Id", id);
            using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;
            return new RequestHeader
            {
                Status = r.GetString(0),
                RequestType = r.GetString(1),
                RequestNumber = r.GetString(2),
                RequesterEmpId = r.IsDBNull(3) ? null : r.GetInt32(3),
                ComId = r.GetInt32(4),
                BranchId = r.GetInt32(5),
                DepartmentId = r.GetInt32(6),
                RequesterIsManager = r.GetInt32(7) == 1,
                RequesterIsITManager = r.GetInt32(8) == 1
            };
        }

        // The row is found by role, not by step number: requests filed before the Manager step moved in front of IT
        // keep their old numbers (IT 2, Manager 3), and a second Manager row would be signed twice.
        private static async Task EnsureApprovalRowAsync(SqlConnection con, SqlTransaction tx, int requestId, int step, string roleName)
        {
            using var cmd = new SqlCommand(@"
                IF NOT EXISTS (SELECT 1 FROM dbo.AssetRequestApproval WHERE AssetRequestId = @Id AND ApprovalRole = @Role)
                    INSERT INTO dbo.AssetRequestApproval (AssetRequestId, StepOrder, ApprovalRole)
                    VALUES (@Id, @Step, @Role)", con, tx);
            cmd.Parameters.AddWithValue("@Id", requestId);
            cmd.Parameters.AddWithValue("@Step", step);
            cmd.Parameters.AddWithValue("@Role", roleName);
            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>True when the given user approved the given step of this request.</summary>
        private static async Task<bool> SignedByAsync(SqlConnection con, SqlTransaction tx, int requestId, string roleName, int userId)
        {
            using var cmd = new SqlCommand(@"
                SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.AssetRequestApproval
                                         WHERE AssetRequestId = @Id AND ApprovalRole = @Role
                                           AND Decision = 'Approved' AND ApproverUserId = @UserId)
                            THEN 1 ELSE 0 END", con, tx);
            cmd.Parameters.AddWithValue("@Id", requestId);
            cmd.Parameters.AddWithValue("@Role", roleName);
            cmd.Parameters.AddWithValue("@UserId", userId);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        }

        /// <summary>True when the given role (Supervisor, Manager, IT, Comptroller) has signed this request.</summary>
        private static async Task<bool> HasSignedAsync(SqlConnection con, SqlTransaction tx, int requestId, string roleName)
        {
            using var cmd = new SqlCommand(@"
                SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.AssetRequestApproval
                                         WHERE AssetRequestId = @Id AND ApprovalRole = @Role AND Decision = 'Approved')
                            THEN 1 ELSE 0 END", con, tx);
            cmd.Parameters.AddWithValue("@Id", requestId);
            cmd.Parameters.AddWithValue("@Role", roleName);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        }

        private static bool IsOwnRequest(AssetActor actor, int? requesterEmpId) =>
            actor.EmployeeId.HasValue && requesterEmpId.HasValue && actor.EmployeeId.Value == requesterEmpId.Value;

        private static bool InManagerScope(AssetActor actor, RequestHeader h) =>
            actor.CompanyId == h.ComId && actor.BranchId == h.BranchId && actor.DepartmentId == h.DepartmentId;

        private static void TryRollback(SqlTransaction tx)
        {
            try { tx.Rollback(); } catch { /* already completed or connection lost */ }
        }

        private static string? Truncate(string? s, int max) =>
            s == null ? null : (s.Length <= max ? s : s.Substring(0, max));

        private static string RequestSelect(bool adColumns) => $@"
            SELECT r.AssetRequestId, r.RequestNumber, r.RequestType, r.RequesterEmpId, {(adColumns ? "COALESCE(e.Name, r.RequesterName)" : "e.Name")}, e.Position,
                   r.ComId, c.Name, r.BranchId, b.Name, r.DepartmentId, d.Name,
                   r.Status, r.Justification, r.RejectionReason, COALESCE(sbe.Name, sbu.Name),
                   r.CreatedDate, r.CompletedDate,
                   CASE WHEN {string.Format(ManagerPositionPredicate, "e.Position")} THEN 1 ELSE 0 END,
                   {(adColumns ? "r.RequesterEmail" : "CAST(NULL AS NVARCHAR(255))")}, CASE WHEN r.RequesterEmpId IS NULL THEN 1 ELSE 0 END, r.AssessmentNote, r.ITRecommendation, r.PurchaseRequestNo
            FROM dbo.AssetRequest r
            LEFT JOIN dbo.Employee e ON e.EmpId = r.RequesterEmpId
            LEFT JOIN dbo.Company c ON c.ComId = r.ComId
            LEFT JOIN dbo.Branch b ON b.BranchId = r.BranchId
            LEFT JOIN dbo.Department d ON d.DeptId = r.DepartmentId
            LEFT JOIN dbo.[User] sbu ON sbu.UserId = r.SubmittedByUserId
            LEFT JOIN dbo.Employee sbe ON sbe.EmpId = sbu.EmpId";

        private static async Task<List<AssetRequestViewModel>> ReadRequestsAsync(
            SqlConnection con, string sql, Action<SqlCommand> addParams)
        {
            var list = new List<AssetRequestViewModel>();
            using var cmd = new SqlCommand(sql, con);
            addParams(cmd);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                list.Add(new AssetRequestViewModel
                {
                    AssetRequestId = r.GetInt32(0),
                    RequestNumber = r.GetString(1),
                    RequestType = r.GetString(2),
                    RequesterEmpId = r.IsDBNull(3) ? null : r.GetInt32(3),
                    RequesterName = r.IsDBNull(4) ? string.Empty : r.GetString(4),
                    RequesterPosition = r.IsDBNull(5) ? null : r.GetString(5),
                    ComId = r.GetInt32(6),
                    CompanyName = r.IsDBNull(7) ? null : r.GetString(7),
                    BranchId = r.GetInt32(8),
                    BranchName = r.IsDBNull(9) ? null : r.GetString(9),
                    DepartmentId = r.GetInt32(10),
                    DepartmentName = r.IsDBNull(11) ? null : r.GetString(11),
                    Status = r.GetString(12),
                    Justification = r.GetString(13),
                    RejectionReason = r.IsDBNull(14) ? null : r.GetString(14),
                    SubmittedByName = r.IsDBNull(15) ? null : r.GetString(15),
                    CreatedDate = r.GetDateTime(16),
                    CompletedDate = r.IsDBNull(17) ? null : r.GetDateTime(17),
                    RequesterIsManager = r.GetInt32(18) == 1,
                    RequesterEmail = r.IsDBNull(19) ? null : r.GetString(19),
                    IsAdRequester = r.GetInt32(20) == 1,
                    AssessmentNote = r.IsDBNull(21) ? null : r.GetString(21),
                    ITRecommendation = r.IsDBNull(22) ? null : r.GetString(22),
                    PurchaseRequestNo = r.IsDBNull(23) ? null : r.GetString(23)
                });
            }
            return list;
        }

        /// <summary>Loads items, assessments and approvals for the given requests (parameterized IN list).</summary>
        private static async Task LoadChildrenAsync(SqlConnection con, List<AssetRequestViewModel> requests, bool includeSignatures)
        {
            if (requests.Count == 0) return;
            var byId = requests.ToDictionary(r => r.AssetRequestId);

            string InList(SqlCommand cmd)
            {
                var names = new List<string>();
                int i = 0;
                foreach (var id in byId.Keys)
                {
                    string n = "@r" + i++;
                    cmd.Parameters.AddWithValue(n, id);
                    names.Add(n);
                }
                return string.Join(",", names);
            }

            // Items
            using (var cmd = new SqlCommand())
            {
                cmd.Connection = con;
                string inList = InList(cmd);
                cmd.CommandText = $@"
                    SELECT i.AssetRequestItemId, i.AssetRequestId, i.ReplacesItemId, ri.Name, ri.SerialNumber, ri.ModelNumber,
                           i.RequestedCategoryId, cat.Name, i.RequestedDescription, i.RequestedModel, i.RequestedQuantity,
                           i.DecidedItemId, i.DecidedDescription, i.DecidedModel, i.DecidedQuantity, i.DecidedAmount,
                           COALESCE(dbe.Name, dbu.Name), i.DecidedAt
                    FROM dbo.AssetRequestItem i
                    LEFT JOIN dbo.Item ri ON ri.ItemId = i.ReplacesItemId
                    LEFT JOIN dbo.ItemCategory cat ON cat.CategoryId = i.RequestedCategoryId
                    LEFT JOIN dbo.[User] dbu ON dbu.UserId = i.DecidedByUserId
                    LEFT JOIN dbo.Employee dbe ON dbe.EmpId = dbu.EmpId
                    WHERE i.AssetRequestId IN ({inList})
                    ORDER BY i.AssetRequestId, i.AssetRequestItemId";
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var item = new AssetRequestItemViewModel
                    {
                        AssetRequestItemId = r.GetInt32(0),
                        AssetRequestId = r.GetInt32(1),
                        ReplacesItemId = r.IsDBNull(2) ? null : r.GetInt32(2),
                        ReplacesItemName = r.IsDBNull(3) ? null : r.GetString(3),
                        ReplacesSerialNumber = r.IsDBNull(4) ? null : r.GetString(4),
                        ReplacesModelNumber = r.IsDBNull(5) ? null : r.GetString(5),
                        RequestedCategoryId = r.IsDBNull(6) ? null : r.GetInt32(6),
                        RequestedCategoryName = r.IsDBNull(7) ? null : r.GetString(7),
                        RequestedDescription = r.GetString(8),
                        RequestedModel = r.IsDBNull(9) ? null : r.GetString(9),
                        RequestedQuantity = r.GetInt32(10),
                        DecidedItemId = r.IsDBNull(11) ? null : r.GetInt32(11),
                        DecidedDescription = r.IsDBNull(12) ? null : r.GetString(12),
                        DecidedModel = r.IsDBNull(13) ? null : r.GetString(13),
                        DecidedQuantity = r.IsDBNull(14) ? null : r.GetInt32(14),
                        DecidedAmount = r.IsDBNull(15) ? null : r.GetDecimal(15),
                        DecidedByName = r.IsDBNull(16) ? null : r.GetString(16),
                        DecidedAt = r.IsDBNull(17) ? null : r.GetDateTime(17)
                    };
                    byId[item.AssetRequestId].Items.Add(item);
                }
            }

            // Assessments
            using (var cmd = new SqlCommand())
            {
                cmd.Connection = con;
                string inList = InList(cmd);
                cmd.CommandText = $@"
                    SELECT a.AssetRequestId, a.AssessmentId, a.AssetRequestItemId, a.ConditionId, cn.ConditionName,
                           a.Findings, a.Recommendation, COALESCE(ae.Name, au.Name), a.AssessedAt
                    FROM dbo.AssetRequestAssessment a
                    LEFT JOIN dbo.Condition cn ON cn.ConditionID = a.ConditionId
                    LEFT JOIN dbo.[User] au ON au.UserId = a.AssessedByUserId
                    LEFT JOIN dbo.Employee ae ON ae.EmpId = au.EmpId
                    WHERE a.AssetRequestId IN ({inList})
                    ORDER BY a.AssetRequestId, a.AssessmentId";
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    byId[r.GetInt32(0)].Assessments.Add(new AssetAssessmentViewModel
                    {
                        AssessmentId = r.GetInt32(1),
                        AssetRequestItemId = r.IsDBNull(2) ? null : r.GetInt32(2),
                        ConditionId = r.IsDBNull(3) ? null : r.GetInt32(3),
                        ConditionName = r.IsDBNull(4) ? null : r.GetString(4),
                        Findings = r.IsDBNull(5) ? null : r.GetString(5),
                        Recommendation = r.GetString(6),
                        AssessedByName = r.IsDBNull(7) ? null : r.GetString(7),
                        AssessedAt = r.GetDateTime(8)
                    });
                }
            }

            // Approvals
            using (var cmd = new SqlCommand())
            {
                cmd.Connection = con;
                string inList = InList(cmd);
                cmd.Parameters.AddWithValue("@IncludeSig", includeSignatures ? 1 : 0);
                cmd.CommandText = $@"
                    SELECT p.AssetRequestId, p.ApprovalId, p.StepOrder, p.ApprovalRole, p.Decision,
                           COALESCE(pe.Name, pu.Name), afe.Name, p.Remarks, p.DecidedAt,
                           CASE WHEN @IncludeSig = 1 THEN p.SignatureData END,
                           p.SignatureSource, p.SignatureFileName, p.SignerPosition, p.SignerCompany, p.SignerBranch,
                           CASE WHEN p.SignatureData IS NULL THEN 0 ELSE 1 END, p.ApproverUserId
                    FROM dbo.AssetRequestApproval p
                    LEFT JOIN dbo.[User] pu ON pu.UserId = p.ApproverUserId
                    LEFT JOIN dbo.Employee pe ON pe.EmpId = p.ApproverEmpId
                    LEFT JOIN dbo.Employee afe ON afe.EmpId = p.ActedForEmpId
                    WHERE p.AssetRequestId IN ({inList})
                    ORDER BY p.AssetRequestId, p.StepOrder";
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var approval = new AssetApprovalViewModel
                    {
                        ApprovalId = r.GetInt32(1),
                        StepOrder = Convert.ToInt32(r.GetValue(2)),
                        ApprovalRole = r.GetString(3),
                        Decision = r.GetString(4),
                        ApproverName = r.IsDBNull(5) ? null : r.GetString(5),
                        ActedForName = r.IsDBNull(6) ? null : r.GetString(6),
                        Remarks = r.IsDBNull(7) ? null : r.GetString(7),
                        DecidedAt = r.IsDBNull(8) ? null : r.GetDateTime(8),
                        SignatureData = r.IsDBNull(9) ? null : r.GetString(9),
                        SignatureSource = r.IsDBNull(10) ? null : r.GetString(10),
                        SignatureFileName = r.IsDBNull(11) ? null : r.GetString(11),
                        SignerPosition = r.IsDBNull(12) ? null : r.GetString(12),
                        SignerCompany = r.IsDBNull(13) ? null : r.GetString(13),
                        SignerBranch = r.IsDBNull(14) ? null : r.GetString(14),
                        HasSignature = r.GetInt32(15) == 1,
                        ApproverUserId = r.IsDBNull(16) ? null : r.GetInt32(16)
                    };
                    byId[r.GetInt32(0)].Approvals.Add(approval);
                }
            }
        }
    }
}
