using System.Data;
using Microsoft.Data.SqlClient;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.Repositories
{
    /// <summary>
    /// Asset Management: what happens after an asset request is Approved.
    ///
    ///   Receive  (IN)  creates the unit in the inventory, the way the desktop does when it adds an item.
    ///   Issue    (OUT) hands the unit to the requester or the department, the way the desktop's Bulk Deploy does:
    ///                  a Request and a dispatched Set, with the Inventory and audit rows that go with them.
    ///   Return         takes the replaced asset back and, if wanted, disposes of it or sells it, the way the
    ///                  desktop's lifecycle decision does.
    ///
    /// Every action is one transaction. MATCHES: Yakult.Inventory.App SetBulkDeployRepository (create unit and
    /// deploy), ItemRepository.InsertItemGraph (add item) and ItemLifecycleDecisionRepository.ExecuteSellOrDisposeAsync.
    /// The extra link tables (dbo.AssetFulfillmentUnit / dbo.AssetFulfillmentReturn) only record which request each
    /// unit belongs to and who signed for it.
    /// </summary>
    public interface IAssetManagementRepository
    {
        /// <summary>False until Migration_AssetFulfillment_CreateTables.sql has run.</summary>
        Task<bool> IsReadyAsync();
        Task<FulfillmentCounts> GetCountsAsync();
        Task<List<FulfillmentRow>> GetQueueAsync(string queue);
        Task<(List<FulfillmentRow> Rows, int Total)> GetHistoryAsync(string? search, int page, int pageSize);
        Task<FulfillmentDetailsViewModel?> GetDetailsAsync(int assetRequestId);
        Task<FulfillmentResult> ReceiveAsync(ReceiveInput input, AssetActor actor);
        Task<FulfillmentResult> IssueAsync(IssueInput input, AssetActor actor);
        Task<FulfillmentResult> ReturnAsync(ReturnInput input, AssetActor actor);
    }

    public class AssetManagementRepository : IAssetManagementRepository
    {
        private const int MaxSignatureChars = 8_000_000;

        private static bool _ready;
        private static DateTime _readyCheckedAt = DateTime.MinValue;

        private readonly IConnectionStringProvider _conn;
        private readonly IAssetRequestWebRepository _requests;
        private readonly ILogger<AssetManagementRepository> _logger;

        public AssetManagementRepository(
            IConnectionStringProvider conn,
            IAssetRequestWebRepository requests,
            ILogger<AssetManagementRepository> logger)
        {
            _conn = conn;
            _requests = requests;
            _logger = logger;
        }

        private SqlConnection NewConnection() => new(_conn.GetConnectionString());

        public async Task<bool> IsReadyAsync()
        {
            if (_ready) return true;
            if (DateTime.UtcNow - _readyCheckedAt < TimeSpan.FromSeconds(20)) return false;

            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand(@"
                SELECT CASE WHEN OBJECT_ID('dbo.AssetFulfillmentUnit', 'U') IS NOT NULL
                             AND OBJECT_ID('dbo.AssetFulfillmentReturn', 'U') IS NOT NULL
                             AND OBJECT_ID('dbo.vw_AssetFulfillment', 'V') IS NOT NULL
                             AND OBJECT_ID('dbo.AssetFulfillmentSignature', 'U') IS NOT NULL
                             AND COL_LENGTH('dbo.AssetFulfillmentUnit', 'SignatureId') IS NOT NULL
                            THEN 1 ELSE 0 END", con);
            _ready = Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
            _readyCheckedAt = DateTime.UtcNow;
            return _ready;
        }

        // ── Queues ───────────────────────────────────────────────────────────

        public async Task<FulfillmentCounts> GetCountsAsync()
        {
            var counts = new FulfillmentCounts();
            if (!await IsReadyAsync()) return counts;

            using var con = NewConnection();
            await con.OpenAsync();
            using var cmd = new SqlCommand("SELECT Stage, COUNT(*) FROM dbo.vw_AssetFulfillment GROUP BY Stage", con);
            using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                int n = r.GetInt32(1);
                switch (r.GetString(0))
                {
                    case FulfillmentStage.ToReceive:
                    case FulfillmentStage.PartiallyReceived: counts.ToReceive += n; break;
                    case FulfillmentStage.ToIssue: counts.ToIssue += n; break;
                    case FulfillmentStage.ToRetrieve: counts.ToRetrieve += n; break;
                    case FulfillmentStage.Completed: counts.Completed += n; break;
                }
            }
            return counts;
        }

        private static async Task<bool> HasAdColumnsAsync(SqlConnection con)
        {
            using var cmd = new SqlCommand("SELECT CASE WHEN COL_LENGTH('dbo.AssetRequest', 'RequesterName') IS NOT NULL THEN 1 ELSE 0 END", con);
            return Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 1;
        }

        private static string RowSelect(bool adColumns) => $@"
            SELECT f.AssetRequestId, f.RequestNumber, r.RequestType,
                   {(adColumns ? "COALESCE(e.Name, r.RequesterName)" : "e.Name")}, d.Name, b.Name, c.Name,
                   r.CompletedDate, f.RequiredUnits, f.ReceivedUnits, f.IssuedUnits, f.ReplaceLines, f.ReturnedLines, f.Stage,
                   (SELECT TOP 1 COALESCE(i.DecidedDescription, i.RequestedDescription)
                    FROM dbo.AssetRequestItem i WHERE i.AssetRequestId = r.AssetRequestId ORDER BY i.AssetRequestItemId)
                   + CASE WHEN (SELECT COUNT(*) FROM dbo.AssetRequestItem x WHERE x.AssetRequestId = r.AssetRequestId) > 1
                          THEN ' (+' + CAST((SELECT COUNT(*) FROM dbo.AssetRequestItem x WHERE x.AssetRequestId = r.AssetRequestId) - 1 AS VARCHAR(10)) + ' more)'
                          ELSE '' END
            FROM dbo.vw_AssetFulfillment f
            JOIN dbo.AssetRequest r ON r.AssetRequestId = f.AssetRequestId
            LEFT JOIN dbo.Employee e ON e.EmpId = r.RequesterEmpId
            LEFT JOIN dbo.Department d ON d.DeptId = r.DepartmentId
            LEFT JOIN dbo.Branch b ON b.BranchId = r.BranchId
            LEFT JOIN dbo.Company c ON c.ComId = r.ComId";

        private static FulfillmentRow ReadRow(SqlDataReader r) => new()
        {
            AssetRequestId = r.GetInt32(0),
            RequestNumber = r.GetString(1),
            RequestType = r.GetString(2),
            RequesterName = r.IsDBNull(3) ? "Network account" : r.GetString(3),
            DepartmentName = r.IsDBNull(4) ? null : r.GetString(4),
            BranchName = r.IsDBNull(5) ? null : r.GetString(5),
            CompanyName = r.IsDBNull(6) ? null : r.GetString(6),
            ApprovedDate = r.IsDBNull(7) ? null : r.GetDateTime(7),
            RequiredUnits = r.GetInt32(8),
            ReceivedUnits = r.GetInt32(9),
            IssuedUnits = r.GetInt32(10),
            ReplaceLines = r.GetInt32(11),
            ReturnedLines = r.GetInt32(12),
            Stage = r.GetString(13),
            ItemSummary = r.IsDBNull(14) ? string.Empty : r.GetString(14)
        };

        public async Task<List<FulfillmentRow>> GetQueueAsync(string queue)
        {
            var list = new List<FulfillmentRow>();
            if (!await IsReadyAsync()) return list;

            var stages = FulfillmentStage.StagesFor(queue);
            using var con = NewConnection();
            await con.OpenAsync();
            bool ad = await HasAdColumnsAsync(con);

            using var cmd = new SqlCommand();
            cmd.Connection = con;
            var names = new List<string>();
            for (int i = 0; i < stages.Length; i++)
            {
                names.Add("@s" + i);
                cmd.Parameters.AddWithValue("@s" + i, stages[i]);
            }
            cmd.CommandText = RowSelect(ad) + $" WHERE f.Stage IN ({string.Join(",", names)}) ORDER BY r.CompletedDate ASC, f.AssetRequestId ASC";

            using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync()) list.Add(ReadRow(rd));
            return list;
        }

        public async Task<(List<FulfillmentRow> Rows, int Total)> GetHistoryAsync(string? search, int page, int pageSize)
        {
            var list = new List<FulfillmentRow>();
            if (!await IsReadyAsync()) return (list, 0);
            if (page < 1) page = 1;
            if (pageSize < 1) pageSize = 20;

            using var con = NewConnection();
            await con.OpenAsync();
            bool ad = await HasAdColumnsAsync(con);

            string? like = string.IsNullOrWhiteSpace(search) ? null : "%" + search.Trim().Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]") + "%";
            string filter = $@" WHERE f.Stage = 'Completed'
                AND (@Like IS NULL OR f.RequestNumber LIKE @Like OR {(ad ? "COALESCE(e.Name, r.RequesterName)" : "e.Name")} LIKE @Like OR d.Name LIKE @Like
                     OR EXISTS (SELECT 1 FROM dbo.AssetFulfillmentUnit u JOIN dbo.Item it ON it.ItemId = u.ItemId
                                WHERE u.AssetRequestId = f.AssetRequestId AND (u.SerialNumber LIKE @Like OR it.Name LIKE @Like)))";

            int total;
            using (var cnt = new SqlCommand($@"
                SELECT COUNT(*) FROM dbo.vw_AssetFulfillment f
                JOIN dbo.AssetRequest r ON r.AssetRequestId = f.AssetRequestId
                LEFT JOIN dbo.Employee e ON e.EmpId = r.RequesterEmpId
                LEFT JOIN dbo.Department d ON d.DeptId = r.DepartmentId {filter}", con))
            {
                cnt.Parameters.AddWithValue("@Like", (object?)like ?? DBNull.Value);
                total = Convert.ToInt32(await cnt.ExecuteScalarAsync());
            }

            using var cmd = new SqlCommand(RowSelect(ad) + filter + " ORDER BY r.CompletedDate DESC, f.AssetRequestId DESC OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY", con);
            cmd.Parameters.AddWithValue("@Like", (object?)like ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Skip", (page - 1) * pageSize);
            cmd.Parameters.AddWithValue("@Take", pageSize);
            using var rd = await cmd.ExecuteReaderAsync();
            while (await rd.ReadAsync()) list.Add(ReadRow(rd));
            return (list, total);
        }

        // ── Details ──────────────────────────────────────────────────────────

        public async Task<FulfillmentDetailsViewModel?> GetDetailsAsync(int assetRequestId)
        {
            if (!await IsReadyAsync()) return null;

            var req = await _requests.GetByIdAsync(assetRequestId, includeSignatures: false);
            if (req == null || req.Status != AssetRequestStatus.Approved) return null;

            var vm = new FulfillmentDetailsViewModel { Request = req };

            using var con = NewConnection();
            await con.OpenAsync();

            using (var cmd = new SqlCommand("SELECT Stage FROM dbo.vw_AssetFulfillment WHERE AssetRequestId = @Id", con))
            {
                cmd.Parameters.AddWithValue("@Id", assetRequestId);
                var v = await cmd.ExecuteScalarAsync();
                vm.Stage = v == null || v == DBNull.Value ? FulfillmentStage.ToReceive : (string)v;
            }

            foreach (var i in req.Items)
            {
                vm.Lines.Add(new FulfillmentLineView
                {
                    AssetRequestItemId = i.AssetRequestItemId,
                    Description = i.HasDecision ? i.DecidedDescription! : i.RequestedDescription,
                    Model = i.HasDecision ? i.DecidedModel : i.RequestedModel,
                    Quantity = i.DecidedQuantity ?? i.RequestedQuantity,
                    Amount = i.DecidedAmount,
                    CategoryId = i.RequestedCategoryId,
                    CategoryName = i.RequestedCategoryName,
                    ReplacesItemId = i.ReplacesItemId,
                    ReplacesName = i.ReplacesItemName,
                    ReplacesSerial = i.ReplacesSerialNumber,
                    ReplacesModel = i.ReplacesModelNumber
                });
            }

            using (var cmd = new SqlCommand(@"
                SELECT u.UnitId, u.AssetRequestItemId, u.ItemId, it.Name, u.SerialNumber, it.ModelNumber, u.Status, u.CreatedItem,
                       u.ReceivedAt, COALESCE(rce.Name, rcu.Name), u.IssuedAt, COALESCE(ise.Name, isu.Name),
                       te.Name, td.Name, s.SetCode, u.SetId, u.ReqId, u.ReceiverName,
                       CASE WHEN u.SignatureId IS NOT NULL OR u.SignatureData IS NOT NULL THEN 1 ELSE 0 END
                FROM dbo.AssetFulfillmentUnit u
                JOIN dbo.Item it ON it.ItemId = u.ItemId
                LEFT JOIN dbo.[User] rcu ON rcu.UserId = u.ReceivedByUserId
                LEFT JOIN dbo.Employee rce ON rce.EmpId = rcu.EmpId
                LEFT JOIN dbo.[User] isu ON isu.UserId = u.IssuedByUserId
                LEFT JOIN dbo.Employee ise ON ise.EmpId = isu.EmpId
                LEFT JOIN dbo.Employee te ON te.EmpId = u.IssuedToEmpId
                LEFT JOIN dbo.Department td ON td.DeptId = u.IssuedToDeptId
                LEFT JOIN dbo.[Set] s ON s.SetId = u.SetId
                WHERE u.AssetRequestId = @Id
                ORDER BY u.UnitId", con))
            {
                cmd.Parameters.AddWithValue("@Id", assetRequestId);
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    var unit = new FulfillmentUnitView
                    {
                        UnitId = r.GetInt32(0),
                        AssetRequestItemId = r.GetInt32(1),
                        ItemId = r.GetInt32(2),
                        ItemName = r.IsDBNull(3) ? null : r.GetString(3),
                        SerialNumber = r.IsDBNull(4) ? null : r.GetString(4),
                        ModelNumber = r.IsDBNull(5) ? null : r.GetString(5),
                        Status = r.GetString(6),
                        CreatedItem = r.GetBoolean(7),
                        ReceivedAt = r.GetDateTime(8),
                        ReceivedByName = r.IsDBNull(9) ? null : r.GetString(9),
                        IssuedAt = r.IsDBNull(10) ? null : r.GetDateTime(10),
                        IssuedByName = r.IsDBNull(11) ? null : r.GetString(11),
                        IssuedToName = r.IsDBNull(12) ? null : r.GetString(12),
                        IssuedToDepartment = r.IsDBNull(13) ? null : r.GetString(13),
                        SetCode = r.IsDBNull(14) ? null : r.GetString(14),
                        SetId = r.IsDBNull(15) ? null : r.GetInt32(15),
                        ReqId = r.IsDBNull(16) ? null : r.GetInt32(16),
                        ReceiverName = r.IsDBNull(17) ? null : r.GetString(17),
                        HasSignature = r.GetInt32(18) == 1
                    };
                    vm.Lines.FirstOrDefault(l => l.AssetRequestItemId == unit.AssetRequestItemId)?.Units.Add(unit);
                }
            }

            using (var cmd = new SqlCommand(@"
                SELECT x.ReturnId, x.AssetRequestItemId, x.ItemId, x.Decision, x.ReturnedAt, COALESCE(e.Name, u.Name),
                       x.ReturnedByName, x.RecipientName, x.SaleAmount, x.Remarks
                FROM dbo.AssetFulfillmentReturn x
                LEFT JOIN dbo.[User] u ON u.UserId = x.ReceivedByUserId
                LEFT JOIN dbo.Employee e ON e.EmpId = u.EmpId
                WHERE x.AssetRequestId = @Id", con))
            {
                cmd.Parameters.AddWithValue("@Id", assetRequestId);
                using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    int lineId = r.GetInt32(1);
                    var line = vm.Lines.FirstOrDefault(l => l.AssetRequestItemId == lineId);
                    if (line == null) continue;
                    line.Return = new FulfillmentReturnView
                    {
                        ReturnId = r.GetInt32(0),
                        ItemId = r.GetInt32(2),
                        Decision = r.GetString(3),
                        ReturnedAt = r.GetDateTime(4),
                        ReceivedByName = r.IsDBNull(5) ? null : r.GetString(5),
                        ReturnedByName = r.IsDBNull(6) ? null : r.GetString(6),
                        RecipientName = r.IsDBNull(7) ? null : r.GetString(7),
                        SaleAmount = r.IsDBNull(8) ? null : r.GetDecimal(8),
                        Remarks = r.IsDBNull(9) ? null : r.GetString(9)
                    };
                }
            }

            using (var cmd = new SqlCommand("SELECT CategoryId, Name FROM dbo.ItemCategory ORDER BY Name", con))
            using (var r = await cmd.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                    vm.Categories.Add(new AssetLookupOption { Id = r.GetInt32(0), Name = r.GetString(1) });
            }

            return vm;
        }

        // ── Shared helpers ───────────────────────────────────────────────────

        private sealed class RequestHead
        {
            public string Status { get; set; } = string.Empty;
            public string RequestNumber { get; set; } = string.Empty;
            public string RequestType { get; set; } = string.Empty;
            public int? RequesterEmpId { get; set; }
            public int ComId { get; set; }
            public int BranchId { get; set; }
            public int DepartmentId { get; set; }
        }

        private static async Task<RequestHead?> LoadHeadAsync(SqlConnection con, SqlTransaction tx, int id)
        {
            using var cmd = new SqlCommand(@"
                SELECT Status, RequestNumber, RequestType, RequesterEmpId, ComId, BranchId, DepartmentId
                FROM dbo.AssetRequest WITH (UPDLOCK, ROWLOCK) WHERE AssetRequestId = @Id", con, tx);
            cmd.Parameters.AddWithValue("@Id", id);
            using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;
            return new RequestHead
            {
                Status = r.GetString(0),
                RequestNumber = r.GetString(1),
                RequestType = r.GetString(2),
                RequesterEmpId = r.IsDBNull(3) ? null : r.GetInt32(3),
                ComId = r.GetInt32(4),
                BranchId = r.GetInt32(5),
                DepartmentId = r.GetInt32(6)
            };
        }

        private static async Task<string?> NameAsync(SqlConnection con, SqlTransaction tx, string table, string idColumn, int? id)
        {
            if (!id.HasValue) return null;
            using var cmd = new SqlCommand($"SELECT Name FROM dbo.[{table}] WHERE {idColumn} = @Id", con, tx);
            cmd.Parameters.AddWithValue("@Id", id.Value);
            var v = await cmd.ExecuteScalarAsync();
            return v == null || v == DBNull.Value ? null : (string)v;
        }

        /// <summary>One row of dbo.ItemAuditTrail, written in the caller's transaction (the desktop writes the same columns).</summary>
        private static async Task AuditAsync(
            SqlConnection con, SqlTransaction tx, int? itemId, string? serial, string action, string direction,
            string referenceType, int? referenceId, string notes, string createdBy,
            int? empId = null, string? empName = null, int? deptId = null, string? deptName = null,
            int? branchId = null, string? branchName = null, string? setCode = null)
        {
            // dbo.ItemAuditTrail is narrower than dbo.Item (serial 50, names 100, set code 20), and a too-long value would fail the whole action.
            serial = Trim(serial, 50);
            createdBy = Trim(createdBy, 50) ?? "portal";
            empName = Trim(empName, 100);
            deptName = Trim(deptName, 100);
            branchName = Trim(branchName, 100);
            setCode = Trim(setCode, 20);
            using var cmd = new SqlCommand(@"
                INSERT INTO dbo.ItemAuditTrail
                    (ItemId, SerialNumber, Action, ActionTime, EmployeeId, EmployeeName, DepartmentId, DepartmentName,
                     BranchId, BranchName, Direction, Status, Location, ReferenceType, ReferenceId, SetCode, Notes, CreatedBy)
                VALUES
                    (@ItemId, @Serial, @Action, @Time, @EmpId, @EmpName, @DeptId, @DeptName,
                     @BranchId, @BranchName, @Direction, 'Completed', NULL, @RefType, @RefId, @SetCode, @Notes, @CreatedBy)", con, tx);
            cmd.Parameters.AddWithValue("@ItemId", (object?)itemId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Serial", (object?)serial ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Action", action);
            cmd.Parameters.AddWithValue("@Time", DateTime.Now);
            cmd.Parameters.AddWithValue("@EmpId", (object?)empId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@EmpName", (object?)empName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@DeptId", (object?)deptId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@DeptName", (object?)deptName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@BranchId", (object?)branchId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@BranchName", (object?)branchName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Direction", direction);
            cmd.Parameters.AddWithValue("@RefType", referenceType);
            cmd.Parameters.AddWithValue("@RefId", (object?)referenceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@SetCode", (object?)setCode ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Notes", notes);
            cmd.Parameters.AddWithValue("@CreatedBy", createdBy);
            await cmd.ExecuteNonQueryAsync();
        }

        private static string? Trim(string? s, int max)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }

        private static void TryRollback(SqlTransaction tx)
        {
            try { tx.Rollback(); } catch { /* already completed or connection lost */ }
        }

        // ── Receive (IN) ─────────────────────────────────────────────────────

        public async Task<FulfillmentResult> ReceiveAsync(ReceiveInput input, AssetActor actor)
        {
            if (!await IsReadyAsync())
                return FulfillmentResult.Fail("Asset Management is not switched on yet. Ask the database administrator to run Migration_AssetFulfillment_CreateTables.sql and Migration_AssetFulfillment_SharedSignature.sql.");

            var units = input.Units.Where(u => u.Receive).ToList();
            if (units.Count == 0) return FulfillmentResult.Fail("Tick the units that arrived.");
            if (units.Count > 100) return FulfillmentResult.Fail("Receive up to 100 units at a time.");

            if (units.Any(u => (u.SerialNumber?.Trim().Length ?? 0) > 50))
                return FulfillmentResult.Fail("A serial number is longer than 50 characters. Check it.");

            // Serial numbers typed twice in the same batch.
            var typed = units.Select(u => Trim(u.SerialNumber, 100)).Where(s => s != null).Select(s => s!.ToLowerInvariant()).ToList();
            if (typed.Count != typed.Distinct().Count())
                return FulfillmentResult.Fail("The same serial number is entered twice.");

            using var con = NewConnection();
            await con.OpenAsync();
            using var tx = con.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                var head = await LoadHeadAsync(con, tx, input.AssetRequestId);
                if (head == null) return FulfillmentResult.Fail("The request was not found.");
                if (head.Status != AssetRequestStatus.Approved)
                    return FulfillmentResult.Fail("Only an approved request can be received.");

                // The request's lines, with what has already been received against each.
                var lines = new Dictionary<int, (string Description, string? Model, int Qty, decimal? Amount, int? CategoryId, int Received)>();
                using (var cmd = new SqlCommand(@"
                    SELECT i.AssetRequestItemId,
                           COALESCE(i.DecidedDescription, i.RequestedDescription), COALESCE(i.DecidedModel, i.RequestedModel),
                           COALESCE(i.DecidedQuantity, i.RequestedQuantity), i.DecidedAmount, i.RequestedCategoryId,
                           (SELECT COUNT(*) FROM dbo.AssetFulfillmentUnit u WHERE u.AssetRequestItemId = i.AssetRequestItemId)
                    FROM dbo.AssetRequestItem i WHERE i.AssetRequestId = @Id", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Id", input.AssetRequestId);
                    using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                        lines[r.GetInt32(0)] = (r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetInt32(3),
                            r.IsDBNull(4) ? null : r.GetDecimal(4), r.IsDBNull(5) ? null : r.GetInt32(5), r.GetInt32(6));
                }

                foreach (var grp in units.GroupBy(u => u.AssetRequestItemId))
                {
                    if (!lines.TryGetValue(grp.Key, out var line))
                        return FulfillmentResult.Fail("A unit does not belong to this request.");
                    if (line.Received + grp.Count() > line.Qty)
                        return FulfillmentResult.Fail($"\"{line.Description}\": only {Math.Max(0, line.Qty - line.Received)} more unit(s) are expected.");
                }

                int conditionId = await ConditionIdAsync(con, tx, "BrandNew", "Good");
                string createdBy = actor.Name;
                DateTime now = DateTime.Now;
                int created = 0, linked = 0;

                foreach (var u in units)
                {
                    var line = lines[u.AssetRequestItemId];
                    string? serial = Trim(u.SerialNumber, 100);
                    string name = Trim(u.Name, 200) ?? Trim(line.Description, 200)!;
                    string? model = Trim(u.ModelNumber, 500) ?? Trim(line.Model, 500);
                    string? fixedAsset = Trim(u.FixedAssetNumber, 400);
                    string? remarks = Trim(u.Remarks, 500);
                    int? categoryId = u.CategoryId ?? line.CategoryId;
                    string? categoryName = await NameAsync(con, tx, "ItemCategory", "CategoryId", categoryId);
                    decimal amount = u.Amount ?? (line.Qty == 1 ? line.Amount ?? 0m : 0m);
                    if (amount < 0) return FulfillmentResult.Fail("An amount cannot be negative.");
                    int warrantyYears = Math.Max(0, Math.Min(20, u.WarrantyYears ?? 0));

                    int itemId;
                    bool createdItem;
                    int? existing = null;
                    if (serial != null)
                    {
                        using var find = new SqlCommand("SELECT TOP 1 ItemId FROM dbo.Item WHERE SerialNumber = @S", con, tx);
                        find.Parameters.AddWithValue("@S", serial);
                        var found = await find.ExecuteScalarAsync();
                        if (found != null && found != DBNull.Value) existing = Convert.ToInt32(found);
                    }

                    if (existing.HasValue)
                    {
                        if (!u.LinkExisting)
                            return FulfillmentResult.Fail($"Serial number {serial} is already registered. Tick \"already registered\" on that unit to use the existing item.");

                        using (var chk = new SqlCommand(@"
                            SELECT (SELECT COUNT(*) FROM dbo.AssetFulfillmentUnit WHERE ItemId = @I),
                                   (SELECT ISNULL(Active, 1) FROM dbo.Item WHERE ItemId = @I),
                                   (SELECT COUNT(*) FROM dbo.Request WHERE ItemId = @I AND SetId IS NOT NULL)", con, tx))
                        {
                            chk.Parameters.AddWithValue("@I", existing.Value);
                            using var r = await chk.ExecuteReaderAsync();
                            await r.ReadAsync();
                            if (r.GetInt32(0) > 0) return FulfillmentResult.Fail($"Serial number {serial} is already part of another asset request.");
                            if (!r.GetBoolean(1)) return FulfillmentResult.Fail($"Serial number {serial} belongs to an archived item.");
                            if (r.GetInt32(2) > 0) return FulfillmentResult.Fail($"Serial number {serial} was already issued to someone. Only an item in stock can be used.");
                        }
                        itemId = existing.Value;
                        createdItem = false;
                    }
                    else
                    {
                        if (u.LinkExisting)
                            return FulfillmentResult.Fail(serial == null
                                ? $"Enter the serial number of the registered item for \"{name}\"."
                                : $"No registered item has serial number {serial}. Untick \"already registered\" to add it as a new item.");

                        // dbo.Item.CategoryId cannot be empty. The request may not have named a category, so IT picks one here.
                        if (!categoryId.HasValue)
                            return FulfillmentResult.Fail($"Choose a category for \"{name}\".");
                        if (categoryName == null)
                            return FulfillmentResult.Fail($"The category chosen for \"{name}\" does not exist.");

                        using var ins = new SqlCommand(@"
                            INSERT INTO dbo.Item
                                (Name, Description, ModelNumber, Active, CategoryId, Category, SerialNumber, UnitOfMeasure, StockOnHand,
                                 DateCreated, CreatedBy, DateModified, ModifiedBy, ItemType, ConditionID, AffectsInventory,
                                 AcquisitionType, IsTrackedAsset, IsBorrowable, Amount, DatePurchased, WarrantyYears,
                                 WarrantyStartDate, WarrantyEndDate, Remarks)
                            VALUES
                                (@Name, @Description, @Model, 1, @CategoryId, @Category, @Serial, 'pcs', 1,
                                 @Now, @UserId, @Now, @UserId, 'Hardware', @Condition, 1,
                                 'Both', 0, 0, @Amount, @Today, @Warranty,
                                 @WarrantyStart, @WarrantyEnd, @Remarks);
                            SELECT CAST(SCOPE_IDENTITY() AS INT);", con, tx);
                        ins.Parameters.AddWithValue("@Name", name);
                        ins.Parameters.AddWithValue("@Description", fixedAsset ?? name);
                        ins.Parameters.AddWithValue("@Model", (object?)model ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@CategoryId", (object?)categoryId ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@Category", (object?)categoryName ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@Serial", (object?)serial ?? DBNull.Value);
                        ins.Parameters.AddWithValue("@Now", now);
                        ins.Parameters.AddWithValue("@UserId", actor.UserId);
                        ins.Parameters.AddWithValue("@Condition", conditionId);
                        ins.Parameters.AddWithValue("@Amount", amount);
                        ins.Parameters.AddWithValue("@Today", now.Date);
                        ins.Parameters.AddWithValue("@Warranty", warrantyYears);
                        ins.Parameters.AddWithValue("@WarrantyStart", warrantyYears > 0 ? now.Date : DBNull.Value);
                        ins.Parameters.AddWithValue("@WarrantyEnd", warrantyYears > 0 ? now.Date.AddYears(warrantyYears) : DBNull.Value);
                        ins.Parameters.AddWithValue("@Remarks", Trim($"Received for asset request {head.RequestNumber}" + (remarks != null ? " | " + remarks : ""), 500)!);
                        itemId = (int)(await ins.ExecuteScalarAsync())!;
                        createdItem = true;

                        // Baseline inventory: the unit exists and is in stock (same as the desktop's add / bulk deploy).
                        using var inv = new SqlCommand(@"
                            INSERT INTO dbo.Inventory (ItemId, EntryType, Quantity, DatePosted, PostedBy, ReqId, SetId, Description, ConditionID, Active)
                            VALUES (@ItemId, 'Positive', 1, @Now, @UserId, NULL, NULL, @Description, @Condition, 1)", con, tx);
                        inv.Parameters.AddWithValue("@ItemId", itemId);
                        inv.Parameters.AddWithValue("@Now", now);
                        inv.Parameters.AddWithValue("@UserId", actor.UserId);
                        inv.Parameters.AddWithValue("@Description", name + (serial != null ? $" (S/N: {serial})" : ""));
                        inv.Parameters.AddWithValue("@Condition", conditionId);
                        await inv.ExecuteNonQueryAsync();

                        // The desktop's add also writes a base renewal record for every new item.
                        using var ren = new SqlCommand(@"
                            INSERT INTO dbo.Renewals (ItemId, PartNumber, RenewalStatus, RenewalCount, IsArchived, CreatedBy, CreatedAt)
                            VALUES (@ItemId, NULL, 'Active', 1, 0, @UserId, GETDATE())", con, tx);
                        ren.Parameters.AddWithValue("@ItemId", itemId);
                        ren.Parameters.AddWithValue("@UserId", actor.UserId);
                        await ren.ExecuteNonQueryAsync();

                        await AuditAsync(con, tx, itemId, serial, "Item Created", "IN", "Item", itemId,
                            $"Received for asset request {head.RequestNumber}", createdBy);
                        created++;
                    }

                    if (!createdItem)
                    {
                        await AuditAsync(con, tx, itemId, serial, "Item Linked to Asset Request", "IN", "AssetRequest", input.AssetRequestId,
                            $"Registered item received for asset request {head.RequestNumber}", createdBy);
                        linked++;
                    }

                    using var link = new SqlCommand(@"
                        INSERT INTO dbo.AssetFulfillmentUnit
                            (AssetRequestId, AssetRequestItemId, ItemId, SerialNumber, Status, CreatedItem, Remarks, ReceivedAt, ReceivedByUserId)
                        VALUES (@Req, @Line, @Item, @Serial, 'InStock', @Created, @Remarks, SYSUTCDATETIME(), @UserId)", con, tx);
                    link.Parameters.AddWithValue("@Req", input.AssetRequestId);
                    link.Parameters.AddWithValue("@Line", u.AssetRequestItemId);
                    link.Parameters.AddWithValue("@Item", itemId);
                    link.Parameters.AddWithValue("@Serial", (object?)serial ?? DBNull.Value);
                    link.Parameters.AddWithValue("@Created", createdItem);
                    link.Parameters.AddWithValue("@Remarks", (object?)remarks ?? DBNull.Value);
                    link.Parameters.AddWithValue("@UserId", actor.UserId);
                    await link.ExecuteNonQueryAsync();
                }

                tx.Commit();
                _logger.LogInformation("[AssetManagement] {User} received {Count} unit(s) for {Number} ({Created} new, {Linked} linked)",
                    actor.UserId, units.Count, head.RequestNumber, created, linked);
                return new FulfillmentResult
                {
                    Success = true,
                    Count = units.Count,
                    AssetRequestId = input.AssetRequestId,
                    RequestNumber = head.RequestNumber,
                    RequesterEmpId = head.RequesterEmpId,
                    Message = $"{units.Count} unit(s) received for {head.RequestNumber}."
                };
            }
            catch (Exception ex)
            {
                TryRollback(tx);
                _logger.LogError(ex, "[AssetManagement] Receive failed for request {Id}", input.AssetRequestId);
                return FulfillmentResult.Fail("Could not receive the units. Nothing was saved. " + (ex is SqlException ? "The database refused the change." : "Please try again."));
            }
        }

        private static async Task<int> ConditionIdAsync(SqlConnection con, SqlTransaction tx, params string[] names)
        {
            foreach (var n in names)
            {
                using var cmd = new SqlCommand("SELECT TOP 1 ConditionID FROM dbo.Condition WHERE ConditionName = @N", con, tx);
                cmd.Parameters.AddWithValue("@N", n);
                var v = await cmd.ExecuteScalarAsync();
                if (v != null && v != DBNull.Value) return Convert.ToInt32(v);
            }
            throw new InvalidOperationException("No usable condition was found in dbo.Condition.");
        }

        // ── Issue (OUT) ──────────────────────────────────────────────────────

        public async Task<FulfillmentResult> IssueAsync(IssueInput input, AssetActor actor)
        {
            if (!await IsReadyAsync())
                return FulfillmentResult.Fail("Asset Management is not switched on yet. Ask the database administrator to run Migration_AssetFulfillment_CreateTables.sql and Migration_AssetFulfillment_SharedSignature.sql.");

            var unitIds = input.UnitIds.Distinct().ToList();
            if (unitIds.Count == 0) return FulfillmentResult.Fail("Tick the units to issue.");

            bool toPerson = !string.Equals(input.Target, "department", StringComparison.OrdinalIgnoreCase);
            string? receiverName = Trim(input.ReceiverName, 150);
            if (receiverName == null) return FulfillmentResult.Fail("Enter the name of the person receiving the items.");

            if (string.IsNullOrWhiteSpace(input.SignatureData))
                return FulfillmentResult.Fail("The receiver's e-signature is required before the items can be issued.");
            if (input.SignatureData.Length > MaxSignatureChars) return FulfillmentResult.Fail("The signature file is too large. Maximum size is about 6 MB.");
            if (!input.SignatureData.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return FulfillmentResult.Fail("The signature was not in a valid format.");
            string sigSource = string.Equals(input.SignatureSource, "upload", StringComparison.OrdinalIgnoreCase) ? "upload" : "draw";

            using var con = NewConnection();
            await con.OpenAsync();
            using var tx = con.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                var head = await LoadHeadAsync(con, tx, input.AssetRequestId);
                if (head == null) return FulfillmentResult.Fail("The request was not found.");
                if (head.Status != AssetRequestStatus.Approved) return FulfillmentResult.Fail("Only an approved request can be issued.");
                if (toPerson && !head.RequesterEmpId.HasValue)
                    return FulfillmentResult.Fail("This request came from a network account with no employee record. Issue it to the department instead.");

                // The units asked for: this request's, still in stock.
                var units = new List<(int UnitId, int ItemId, string? Serial, string Name, string? Model)>();
                using (var cmd = new SqlCommand())
                {
                    cmd.Connection = con; cmd.Transaction = tx;
                    var ps = new List<string>();
                    for (int i = 0; i < unitIds.Count; i++) { ps.Add("@u" + i); cmd.Parameters.AddWithValue("@u" + i, unitIds[i]); }
                    cmd.Parameters.AddWithValue("@Req", input.AssetRequestId);
                    cmd.CommandText = $@"
                        SELECT u.UnitId, u.ItemId, u.SerialNumber, it.Name, it.ModelNumber
                        FROM dbo.AssetFulfillmentUnit u WITH (UPDLOCK, ROWLOCK)
                        JOIN dbo.Item it ON it.ItemId = u.ItemId
                        WHERE NOT EXISTS (SELECT 1 FROM dbo.Request q WHERE q.ItemId = u.ItemId AND q.SetId IS NOT NULL)
                          AND u.AssetRequestId = @Req AND u.Status = 'InStock' AND u.UnitId IN ({string.Join(",", ps)})
                        ORDER BY u.UnitId";
                    using var r = await cmd.ExecuteReaderAsync();
                    while (await r.ReadAsync())
                        units.Add((r.GetInt32(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4)));
                }
                if (units.Count != unitIds.Count)
                    return FulfillmentResult.Fail("Some of those units are no longer in stock for this request. Refresh the page.");

                string? deptName = await NameAsync(con, tx, "Department", "DeptId", head.DepartmentId);
                string? branchName = await NameAsync(con, tx, "Branch", "BranchId", head.BranchId);
                string? empName = toPerson ? await NameAsync(con, tx, "Employee", "EmpId", head.RequesterEmpId) : null;
                int? empId = toPerson ? head.RequesterEmpId : null;

                string createdBy = actor.Name;
                DateTime now = DateTime.Now;
                Guid session = Guid.NewGuid();
                string tag = $"[ASSET-REQUEST {head.RequestNumber}]";

                // A Request per unit, the same row Bulk Deploy writes for an issued unit.
                var reqIds = new List<int>();
                foreach (var u in units)
                {
                    using var cmd = new SqlCommand(@"
                        INSERT INTO dbo.Request
                            (DateRequested, Description, Remarks, Status, EntryType, Quantity, IssuedQty,
                             DateCreated, CreatedBy, DateModified, ModifiedBy, ItemId, EmpId,
                             ComId, DeptId, BranchId, SubmissionSessionId, ConditionID, RequestSource, ReceivedById, WorkflowType)
                        VALUES
                            (@Now, @Description, @Remarks, 'Completed', 'Negative', 1, 1,
                             @Now, @UserId, @Now, @UserId, @ItemId, @EmpId,
                             @ComId, @DeptId, @BranchId, @Session, NULL, 'INTERNAL', @ReceivedBy, NULL);
                        SELECT CAST(SCOPE_IDENTITY() AS INT);", con, tx);
                    cmd.Parameters.AddWithValue("@Now", now);
                    cmd.Parameters.AddWithValue("@Description", u.Name + " " + tag);
                    cmd.Parameters.AddWithValue("@Remarks", (object?)Trim(input.Remarks, 400) ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                    cmd.Parameters.AddWithValue("@ItemId", u.ItemId);
                    cmd.Parameters.AddWithValue("@EmpId", (object?)empId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@ComId", head.ComId);
                    cmd.Parameters.AddWithValue("@DeptId", head.DepartmentId);
                    cmd.Parameters.AddWithValue("@BranchId", head.BranchId);
                    cmd.Parameters.AddWithValue("@Session", session);
                    cmd.Parameters.AddWithValue("@ReceivedBy", (object?)empId ?? DBNull.Value);
                    reqIds.Add((int)(await cmd.ExecuteScalarAsync())!);
                }

                // One dispatched Set holds everything issued together.
                string setRemarks = $"{deptName} | ASSET-REQUEST {head.RequestNumber}" + (empName != null ? " | Assigned: " + empName : "");
                int setId;
                using (var cmd = new SqlCommand(@"
                    INSERT INTO dbo.[Set] (CreatedBy, CreatedAt, QRToken, Remarks, DispatchDate, Status)
                    VALUES (@UserId, GETDATE(), NEWID(), @Remarks, SYSDATETIME(), 'Dispatched');
                    SELECT CAST(SCOPE_IDENTITY() AS INT);", con, tx))
                {
                    cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                    cmd.Parameters.AddWithValue("@Remarks", Trim(setRemarks, 400)!);
                    setId = (int)(await cmd.ExecuteScalarAsync())!;
                }

                using (var cmd = new SqlCommand(@"
                    UPDATE dbo.[Set] SET ReqId = @ReqId, SetType = 'Hardware', ComId = @ComId, CurrentBranchId = @BranchId WHERE SetId = @SetId;
                    IF COL_LENGTH('dbo.[Set]', 'CurrentDepartmentId') IS NOT NULL
                        EXEC sp_executesql N'UPDATE dbo.[Set] SET CurrentDepartmentId = @DeptId WHERE SetId = @SetId;', N'@SetId INT, @DeptId INT', @SetId = @SetId, @DeptId = @DeptId;
                    IF COL_LENGTH('dbo.[Set]', 'ReceivedById') IS NOT NULL AND @EmpId IS NOT NULL
                        EXEC sp_executesql N'UPDATE dbo.[Set] SET ReceivedById = @EmpId WHERE SetId = @SetId;', N'@SetId INT, @EmpId INT', @SetId = @SetId, @EmpId = @EmpId;
                    IF COL_LENGTH('dbo.[Set]', 'CurrentEmployeeId') IS NOT NULL AND @EmpId IS NOT NULL
                        EXEC sp_executesql N'UPDATE dbo.[Set] SET CurrentEmployeeId = @EmpId WHERE SetId = @SetId;', N'@SetId INT, @EmpId INT', @SetId = @SetId, @EmpId = @EmpId;", con, tx))
                {
                    cmd.Parameters.AddWithValue("@SetId", setId);
                    cmd.Parameters.AddWithValue("@ReqId", reqIds[0]);
                    cmd.Parameters.AddWithValue("@ComId", head.ComId);
                    cmd.Parameters.AddWithValue("@BranchId", head.BranchId);
                    cmd.Parameters.AddWithValue("@DeptId", head.DepartmentId);
                    cmd.Parameters.AddWithValue("@EmpId", (object?)empId ?? DBNull.Value);
                    await cmd.ExecuteNonQueryAsync();
                }

                string? setCode;
                using (var cmd = new SqlCommand("SELECT SetCode FROM dbo.[Set] WHERE SetId = @SetId", con, tx))
                {
                    cmd.Parameters.AddWithValue("@SetId", setId);
                    var v = await cmd.ExecuteScalarAsync();
                    setCode = v == null || v == DBNull.Value ? null : (string)v;
                }

                // The receiver signs once for the whole handover, so the signature is stored once and every unit points to it.
                int signatureId;
                using (var cmd = new SqlCommand(@"
                    INSERT INTO dbo.AssetFulfillmentSignature (SetId, ReceiverName, SignatureData, SignatureSource, SignatureFileName)
                    VALUES (@SetId, @Receiver, @Sig, @Source, @File);
                    SELECT CAST(SCOPE_IDENTITY() AS INT);", con, tx))
                {
                    cmd.Parameters.AddWithValue("@SetId", setId);
                    cmd.Parameters.AddWithValue("@Receiver", receiverName);
                    cmd.Parameters.Add("@Sig", SqlDbType.NVarChar, -1).Value = input.SignatureData;
                    cmd.Parameters.AddWithValue("@Source", sigSource);
                    cmd.Parameters.AddWithValue("@File", string.IsNullOrWhiteSpace(input.SignatureFileName) ? DBNull.Value : Trim(input.SignatureFileName, 255)!);
                    signatureId = (int)(await cmd.ExecuteScalarAsync())!;
                }

                for (int i = 0; i < units.Count; i++)
                {
                    var u = units[i];
                    int reqId = reqIds[i];

                    using (var cmd = new SqlCommand("UPDATE dbo.Request SET SetId = @SetId WHERE ReqId = @ReqId", con, tx))
                    {
                        cmd.Parameters.AddWithValue("@SetId", setId);
                        cmd.Parameters.AddWithValue("@ReqId", reqId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    using (var cmd = new SqlCommand(@"
                        INSERT INTO dbo.SetItem (SetId, ItemId, ItemCode, Description, Quantity, UnitOfMeasure, UnitPrice, Amount, LineStartDate, CreatedBy)
                        VALUES (@SetId, @ItemId, @Code, @Description, 1, 'pcs', 0, 0, @Now, @UserId)", con, tx))
                    {
                        cmd.Parameters.AddWithValue("@SetId", setId);
                        cmd.Parameters.AddWithValue("@ItemId", u.ItemId);
                        cmd.Parameters.AddWithValue("@Code", (object?)u.Model ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@Description", u.Name);
                        cmd.Parameters.AddWithValue("@Now", now);
                        cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                        await cmd.ExecuteNonQueryAsync();
                    }

                    using (var cmd = new SqlCommand(@"
                        INSERT INTO dbo.Inventory (ItemId, Quantity, EntryType, DatePosted, PostedBy, SetId, ReqId, Description, Active)
                        VALUES (@ItemId, 1, 'Negative', @Now, @UserId, @SetId, @ReqId, @Description, 1)", con, tx))
                    {
                        cmd.Parameters.AddWithValue("@ItemId", u.ItemId);
                        cmd.Parameters.AddWithValue("@Now", now);
                        cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                        cmd.Parameters.AddWithValue("@SetId", setId);
                        cmd.Parameters.AddWithValue("@ReqId", reqId);
                        cmd.Parameters.AddWithValue("@Description", $"Deployed {u.Name} {tag} - Request #{reqId}");
                        await cmd.ExecuteNonQueryAsync();
                    }

                    await AuditAsync(con, tx, u.ItemId, u.Serial, "Request Created", "OUT", "Request", reqId,
                        $"Issued '{u.Name}' {tag} - Request #{reqId}", createdBy,
                        empId, empName, head.DepartmentId, deptName, head.BranchId, branchName, setCode);

                    using (var cmd = new SqlCommand(@"
                        UPDATE dbo.AssetFulfillmentUnit
                        SET Status = 'Issued', IssuedAt = SYSUTCDATETIME(), IssuedByUserId = @UserId,
                            IssuedToEmpId = @EmpId, IssuedToComId = @ComId, IssuedToBranchId = @BranchId, IssuedToDeptId = @DeptId,
                            SetId = @SetId, ReqId = @ReqId, ReceiverName = @Receiver, SignatureId = @SigId
                        WHERE UnitId = @UnitId AND Status = 'InStock'", con, tx))
                    {
                        cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                        cmd.Parameters.AddWithValue("@EmpId", (object?)empId ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("@ComId", head.ComId);
                        cmd.Parameters.AddWithValue("@BranchId", head.BranchId);
                        cmd.Parameters.AddWithValue("@DeptId", head.DepartmentId);
                        cmd.Parameters.AddWithValue("@SetId", setId);
                        cmd.Parameters.AddWithValue("@ReqId", reqId);
                        cmd.Parameters.AddWithValue("@Receiver", receiverName);
                        cmd.Parameters.AddWithValue("@SigId", signatureId);
                        cmd.Parameters.AddWithValue("@UnitId", u.UnitId);
                        if (await cmd.ExecuteNonQueryAsync() == 0)
                        {
                            tx.Rollback();
                            return FulfillmentResult.Fail("A unit was issued by someone else a moment ago. Refresh the page.");
                        }
                    }
                }

                // The dispatch itself, once for the Set (the first unit stands for it, as Bulk Deploy does).
                await AuditAsync(con, tx, units[0].ItemId, units[0].Serial, "Set Dispatched", "OUT", "Set", setId,
                    $"Asset request {head.RequestNumber} dispatched to {deptName}" + (empName != null ? $" ({empName})" : ""), createdBy,
                    empId, empName, head.DepartmentId, deptName, null, null, setCode);

                tx.Commit();
                _logger.LogInformation("[AssetManagement] {User} issued {Count} unit(s) of {Number} in {SetCode}", actor.UserId, units.Count, head.RequestNumber, setCode);
                return new FulfillmentResult
                {
                    Success = true,
                    Count = units.Count,
                    SetId = setId,
                    SetCode = setCode,
                    AssetRequestId = input.AssetRequestId,
                    RequestNumber = head.RequestNumber,
                    RequesterEmpId = head.RequesterEmpId,
                    Message = $"{units.Count} unit(s) issued in {setCode}."
                };
            }
            catch (Exception ex)
            {
                TryRollback(tx);
                _logger.LogError(ex, "[AssetManagement] Issue failed for request {Id}", input.AssetRequestId);
                return FulfillmentResult.Fail("Could not issue the units. Nothing was saved. " + (ex is SqlException ? "The database refused the change." : "Please try again."));
            }
        }

        // ── Return the replaced asset ────────────────────────────────────────

        public async Task<FulfillmentResult> ReturnAsync(ReturnInput input, AssetActor actor)
        {
            if (!await IsReadyAsync())
                return FulfillmentResult.Fail("Asset Management is not switched on yet. Ask the database administrator to run Migration_AssetFulfillment_CreateTables.sql and Migration_AssetFulfillment_SharedSignature.sql.");

            string decision = (input.Decision ?? string.Empty).Trim();
            if (!string.Equals(decision, "Keep", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(decision, "Dispose", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(decision, "Sell", StringComparison.OrdinalIgnoreCase))
                return FulfillmentResult.Fail("Choose what happens to the old asset: keep, dispose or sell.");
            decision = char.ToUpperInvariant(decision[0]) + decision.Substring(1).ToLowerInvariant();
            if (decision == "Sell" && (!input.SaleAmount.HasValue || input.SaleAmount.Value < 0))
                return FulfillmentResult.Fail("Enter the sale amount.");

            using var con = NewConnection();
            await con.OpenAsync();
            using var tx = con.BeginTransaction(IsolationLevel.ReadCommitted);
            try
            {
                var head = await LoadHeadAsync(con, tx, input.AssetRequestId);
                if (head == null) return FulfillmentResult.Fail("The request was not found.");
                if (head.Status != AssetRequestStatus.Approved) return FulfillmentResult.Fail("Only an approved request can have its old asset returned.");

                int itemId;
                using (var cmd = new SqlCommand(@"
                    SELECT ReplacesItemId FROM dbo.AssetRequestItem
                    WHERE AssetRequestItemId = @Line AND AssetRequestId = @Req", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Line", input.AssetRequestItemId);
                    cmd.Parameters.AddWithValue("@Req", input.AssetRequestId);
                    var v = await cmd.ExecuteScalarAsync();
                    if (v == null || v == DBNull.Value) return FulfillmentResult.Fail("That line does not replace an asset.");
                    itemId = Convert.ToInt32(v);
                }

                using (var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.AssetFulfillmentReturn WHERE AssetRequestItemId = @Line", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Line", input.AssetRequestItemId);
                    if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) > 0) return FulfillmentResult.Fail("This asset was already returned.");
                }

                using (var cmd = new SqlCommand("SELECT COUNT(*) FROM dbo.AssetFulfillmentUnit WHERE AssetRequestItemId = @Line AND Status = 'Issued'", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Line", input.AssetRequestItemId);
                    if (Convert.ToInt32(await cmd.ExecuteScalarAsync()) == 0)
                        return FulfillmentResult.Fail("Issue the replacement unit first, then take the old asset back.");
                }

                string? serial;
                string itemName;
                using (var cmd = new SqlCommand("SELECT SerialNumber, Name FROM dbo.Item WHERE ItemId = @I", con, tx))
                {
                    cmd.Parameters.AddWithValue("@I", itemId);
                    using var r = await cmd.ExecuteReaderAsync();
                    if (!await r.ReadAsync()) return FulfillmentResult.Fail("The old asset was not found in the asset register.");
                    serial = r.IsDBNull(0) ? null : r.GetString(0);
                    itemName = r.GetString(1);
                }

                string createdBy = actor.Name;
                string? returnedBy = Trim(input.ReturnedByName, 150);
                string? recipient = Trim(input.RecipientName, 150);
                string? remarks = Trim(input.Remarks, 500);
                int? decisionId = null;

                // The old asset was deployed earlier (a Negative inventory entry), so bring it back into stock first.
                // Without this a kept asset would still look issued, and Dispose/Sell would take it out a second time.
                // Only done when the ledger shows it out (net balance 0 or less), so an item still in stock is left alone.
                using (var cmd = new SqlCommand(@"
                    DECLARE @Net INT = (SELECT ISNULL(SUM(CASE EntryType WHEN 'Positive' THEN Quantity WHEN 'Negative' THEN -Quantity ELSE 0 END), 0)
                                        FROM dbo.Inventory WHERE ItemId = @ItemId AND ISNULL(Active, 1) = 1);
                    IF @Net <= 0
                    BEGIN
                        INSERT INTO dbo.Inventory (ItemId, EntryType, Quantity, DatePosted, PostedBy, ReqId, SetId, Description, ConditionID, Active)
                        SELECT @ItemId, 'Positive', 1, GETDATE(), @UserId, NULL, NULL, @Description, ConditionId, 1
                        FROM dbo.Item WHERE ItemId = @ItemId;
                        UPDATE dbo.Item SET StockOnHand = ISNULL(StockOnHand, 0) + 1, DateModified = GETDATE(), ModifiedBy = @UserId WHERE ItemId = @ItemId;
                    END", con, tx))
                {
                    cmd.Parameters.AddWithValue("@ItemId", itemId);
                    cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                    cmd.Parameters.AddWithValue("@Description", Trim($"Returned for asset request {head.RequestNumber} (ItemId {itemId})", 400)!);
                    await cmd.ExecuteNonQueryAsync();
                }

                // The old asset leaves the requester. Release its set: no holder, department or branch now, because IT holds it.
                // ReceivedById becomes the IT actor, so the requester no longer ranks the asset as assigned to them.
                using (var cmd = new SqlCommand(@"
                    UPDATE s SET CurrentEmployeeId = NULL, CurrentDepartmentId = NULL, CurrentBranchId = NULL, ReceivedById = @ReceivedBy
                    FROM dbo.[Set] s
                    WHERE s.CurrentEmployeeId IS NOT NULL
                      AND s.SetId IN (SELECT si.SetId FROM dbo.SetItem si WHERE si.ItemId = @ItemId);", con, tx))
                {
                    cmd.Parameters.AddWithValue("@ItemId", itemId);
                    cmd.Parameters.AddWithValue("@ReceivedBy", (object?)actor.EmployeeId ?? DBNull.Value);
                    await cmd.ExecuteNonQueryAsync();
                }

                if (decision == "Keep")
                {
                    await AuditAsync(con, tx, itemId, serial, "Asset Returned", "IN", "AssetRequest", input.AssetRequestId,
                        $"Old asset returned for asset request {head.RequestNumber}; kept by IT" + (remarks != null ? " | " + remarks : ""), createdBy);
                }
                else
                {
                    // MATCHES: ItemLifecycleDecisionRepository.ExecuteSellOrDisposeAsync (same checks, same rows).
                    string action = decision == "Sell" ? "Sold" : "Disposed";
                    string typeName = decision == "Sell" ? "SELL" : "DISPOSE";
                    string inventoryDescription = decision == "Sell" ? $"Item sold (ItemId {itemId})" : $"Item disposed (ItemId {itemId})";
                    if (recipient != null) inventoryDescription += $" to {recipient}";
                    if (remarks != null) inventoryDescription += $" | {remarks}";
                    string inspection = action + (recipient != null ? $" | Recipient: {recipient}" : "")
                        + (decision == "Sell" && input.SaleAmount.HasValue ? $" | Amount: {input.SaleAmount.Value:0.00}" : "")
                        + (remarks != null ? $" | {remarks}" : "");

                    inventoryDescription = Trim(inventoryDescription, 400)!;
                    inspection = Trim(inspection, 500)!;

                    const string sql = @"
                        SET NOCOUNT ON;
                        DECLARE @StockOnHand INT = 0, @ConditionId INT = NULL;
                        SELECT @StockOnHand = ISNULL(i.StockOnHand, 0), @ConditionId = i.ConditionId
                        FROM dbo.Item i WITH (UPDLOCK, HOLDLOCK) WHERE i.ItemId = @ItemId;
                        IF @@ROWCOUNT = 0 THROW 51010, 'Item not found.', 1;
                        IF EXISTS (SELECT 1 FROM dbo.ArchiveStatus a WHERE a.EntityType = 'Item' AND a.EntityId = @ItemId AND a.IsArchived = 1)
                            THROW 51011, 'Item is already archived.', 1;
                        IF EXISTS (SELECT 1 FROM dbo.ItemLifecycleDecision d WHERE d.ItemId = @ItemId AND d.DecisionStatus = 'Executed')
                            THROW 51012, 'Item already has an Executed lifecycle decision.', 1;

                        INSERT INTO dbo.ItemInspectionLog (ItemId, ConditionId, InspectedAt, InspectedBy, Recommendation, Notes)
                        VALUES (@ItemId, @ConditionId, SYSUTCDATETIME(), @UserId, @TypeName, @InspectionNotes);

                        DECLARE @DecisionTypeId INT = (SELECT TOP (1) DecisionTypeId FROM dbo.ItemDecisionType WHERE DecisionTypeName = @TypeName);
                        IF @DecisionTypeId IS NULL THROW 51015, 'Decision type not configured (dbo.ItemDecisionType).', 1;

                        INSERT INTO dbo.ItemLifecycleDecision
                            (ItemId, DecisionTypeId, ConditionId, Quantity, DecisionStatus, DecidedAt, DecidedBy, RecipientName, SaleAmount, Remarks)
                        VALUES (@ItemId, @DecisionTypeId, @ConditionId, 1, 'Executed', SYSUTCDATETIME(), @UserId, @Recipient, @SaleAmount, @Remarks);
                        DECLARE @DecisionId INT = CAST(SCOPE_IDENTITY() AS INT);

                        INSERT INTO dbo.Inventory (ItemId, EntryType, Quantity, DatePosted, PostedBy, ReqId, Description, ConditionID, Active)
                        VALUES (@ItemId, 'Negative', 1, SYSUTCDATETIME(), @UserId, NULL, @InventoryDescription, @ConditionId, 1);

                        UPDATE dbo.Item
                        SET StockOnHand = CASE WHEN (ISNULL(StockOnHand, 0) - 1) < 0 THEN 0 ELSE (ISNULL(StockOnHand, 0) - 1) END,
                            Active = 0, DateModified = SYSUTCDATETIME(), ModifiedBy = @UserId
                        WHERE ItemId = @ItemId;

                        MERGE dbo.ArchiveStatus AS tgt
                        USING (SELECT 'Item' AS EntityType, @ItemId AS EntityId) AS src ON tgt.EntityType = src.EntityType AND tgt.EntityId = src.EntityId
                        WHEN MATCHED THEN UPDATE SET IsArchived = 1, ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @ArchivedBy, ArchiveReason = @ArchiveReason, RestoredAt = NULL, RestoredBy = NULL
                        WHEN NOT MATCHED THEN INSERT (EntityType, EntityId, IsArchived, ArchivedAt, ArchivedBy, ArchiveReason) VALUES ('Item', @ItemId, 1, SYSUTCDATETIME(), @ArchivedBy, @ArchiveReason);

                        SELECT @DecisionId;";

                    using var cmd = new SqlCommand(sql, con, tx);
                    cmd.Parameters.AddWithValue("@ItemId", itemId);
                    cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                    cmd.Parameters.AddWithValue("@TypeName", typeName);
                    cmd.Parameters.AddWithValue("@InspectionNotes", inspection);
                    cmd.Parameters.AddWithValue("@Recipient", (object?)recipient ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SaleAmount", decision == "Sell" ? (object)input.SaleAmount!.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@Remarks", (object?)remarks ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@InventoryDescription", inventoryDescription);
                    cmd.Parameters.AddWithValue("@ArchivedBy", createdBy);
                    cmd.Parameters.AddWithValue("@ArchiveReason", action);
                    decisionId = Convert.ToInt32(await cmd.ExecuteScalarAsync());

                    await AuditAsync(con, tx, itemId, serial, decision == "Sell" ? "Item Sold" : "Item Disposed", "OUT", "Item", itemId,
                        inventoryDescription, createdBy, actor.EmployeeId, actor.Name);
                }

                using (var cmd = new SqlCommand(@"
                    INSERT INTO dbo.AssetFulfillmentReturn
                        (AssetRequestId, AssetRequestItemId, ItemId, ReturnedAt, ReceivedByUserId, ReturnedByName, Decision, DecisionId, RecipientName, SaleAmount, Remarks)
                    VALUES (@Req, @Line, @Item, SYSUTCDATETIME(), @UserId, @ReturnedBy, @Decision, @DecisionId, @Recipient, @Sale, @Remarks)", con, tx))
                {
                    cmd.Parameters.AddWithValue("@Req", input.AssetRequestId);
                    cmd.Parameters.AddWithValue("@Line", input.AssetRequestItemId);
                    cmd.Parameters.AddWithValue("@Item", itemId);
                    cmd.Parameters.AddWithValue("@UserId", actor.UserId);
                    cmd.Parameters.AddWithValue("@ReturnedBy", (object?)returnedBy ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Decision", decision);
                    cmd.Parameters.AddWithValue("@DecisionId", (object?)decisionId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Recipient", (object?)recipient ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Sale", decision == "Sell" ? (object)input.SaleAmount!.Value : DBNull.Value);
                    cmd.Parameters.AddWithValue("@Remarks", (object?)remarks ?? DBNull.Value);
                    await cmd.ExecuteNonQueryAsync();
                }

                tx.Commit();
                _logger.LogInformation("[AssetManagement] {User} took back {Item} for {Number}: {Decision}", actor.UserId, itemName, head.RequestNumber, decision);
                return new FulfillmentResult
                {
                    Success = true,
                    Count = 1,
                    AssetRequestId = input.AssetRequestId,
                    RequestNumber = head.RequestNumber,
                    RequesterEmpId = head.RequesterEmpId,
                    Message = decision == "Keep" ? $"{itemName} is back with IT." : $"{itemName} was {(decision == "Sell" ? "sold" : "disposed of")} and archived."
                };
            }
            catch (SqlException ex) when (ex.Number is 51010 or 51011 or 51012 or 51015)
            {
                TryRollback(tx);
                return FulfillmentResult.Fail(ex.Number switch
                {
                    51011 => "The old asset is already archived.",
                    51012 => "The old asset already has a disposal or sale recorded.",
                    51010 => "The old asset was not found in the asset register.",
                    _ => "Disposal and sale are not set up in this database."
                });
            }
            catch (Exception ex)
            {
                TryRollback(tx);
                _logger.LogError(ex, "[AssetManagement] Return failed for request {Id}", input.AssetRequestId);
                return FulfillmentResult.Fail("Could not record the return. Nothing was saved. " + (ex is SqlException ? "The database refused the change." : "Please try again."));
            }
        }
    }
}
