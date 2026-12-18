using Microsoft.AspNetCore.Mvc;
using Inventory.RequestPortal.Extensions;
using Inventory.RequestPortal.Filters;
using Inventory.RequestPortal.Models;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Repositories;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.Controllers
{
    /// <summary>
    /// Asset Management: after an asset request is Approved, IT receives the units (IN), issues them to the
    /// requester or the department (OUT, signed for by the receiver) and takes back the replaced asset.
    /// It sits next to Asset Requests and is off unless AssetManagement:Enabled is true.
    /// </summary>
    [RequireLogin]
    public class AssetManagementController : Controller
    {
        private const int HistoryPageSize = 20;

        private readonly IAssetManagementRepository _am;
        private readonly IAssetAccessService _access;
        private readonly IAssetManagementGate _gate;
        private readonly IAssetNotificationService _notify;
        private readonly IAssetDemoService _demo;
        private readonly ILogger<AssetManagementController> _logger;

        public AssetManagementController(
            IAssetManagementRepository am,
            IAssetAccessService access,
            IAssetManagementGate gate,
            IAssetNotificationService notify,
            IAssetDemoService demo,
            ILogger<AssetManagementController> logger)
        {
            _am = am;
            _access = access;
            _gate = gate;
            _notify = notify;
            _demo = demo;
            _logger = logger;
        }

        /// <summary>The ViewBag flags that _MasterNav and the page header rely on.</summary>
        private void SetCommonViewBag(UserSessionModel? user)
        {
            ViewBag.CurrentUserName = user?.UserName;
            ViewBag.IsLoggedIn      = user?.IsLoggedIn ?? false;
            ViewBag.IsDeveloper     = user?.IsDeveloper ?? false;
            ViewBag.IsITStaff       = user?.IsITStaff ?? false;
            ViewBag.IsITDepartment  = user?.IsITDepartment ?? false;
        }

        /// <summary>Null when the user may use Asset Management; otherwise where to send them.</summary>
        private async Task<(IActionResult? Denied, AssetActor? Actor)> GuardAsync()
        {
            SetCommonViewBag(_access.CurrentUser);
            ViewBag.AssetDemo = _demo.IsEnabled;
            ViewBag.IsDemoAm = _demo.IsEnabled;

            var actor = _access.BuildActor();
            if (actor == null) return (RedirectToAction("Login", "Account"), null);

            // Demo data never touches the database, so it works even while the real gate is off.
            if (_demo.IsEnabled) return (null, actor);

            if (!_gate.Enabled) return (NotFound(), null);

            var access = await _access.GetAccessAsync();
            if (!_gate.CanUse(access))
            {
                TempData["ErrorMessage"] = "Asset Management is for the IT department.";
                return (RedirectToAction("Index", "PortalHub"), null);
            }
            return (null, actor);
        }

        // ── Landing ──────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var (denied, _) = await GuardAsync();
            if (denied != null) return denied;

            if (_demo.IsEnabled)
                return View(new AssetManagementIndexViewModel { Ready = true, Counts = DemoCounts() });

            bool ready = await _am.IsReadyAsync();
            return View(new AssetManagementIndexViewModel { Ready = ready, Counts = ready ? await _am.GetCountsAsync() : new FulfillmentCounts() });
        }

        // ── Queues ───────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Queue(string? queue)
        {
            var (denied, _) = await GuardAsync();
            if (denied != null) return denied;

            string q = (queue ?? "receive").Trim().ToLowerInvariant();
            if (q is not ("receive" or "issue" or "retrieve" or "all")) q = "receive";

            if (_demo.IsEnabled)
            {
                var stages = FulfillmentStage.StagesFor(q);
                return View(new AssetManagementQueueViewModel
                {
                    Queue = q,
                    Ready = true,
                    Counts = DemoCounts(),
                    Rows = DemoRows().Where(r => stages.Contains(r.Stage)).ToList()
                });
            }

            bool ready = await _am.IsReadyAsync();
            return View(new AssetManagementQueueViewModel
            {
                Queue = q,
                Ready = ready,
                Counts = ready ? await _am.GetCountsAsync() : new FulfillmentCounts(),
                Rows = ready ? await _am.GetQueueAsync(q) : new()
            });
        }

        // ── One request ──────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Fulfill(int id)
        {
            var (denied, actor) = await GuardAsync();
            if (denied != null) return denied;

            if (AssetDemoService.IsDemoId(id) && _demo.IsEnabled)
            {
                var demoVm = BuildDemoFulfill(id);
                if (demoVm == null)
                {
                    TempData["ErrorMessage"] = "That demo request is not approved, so it has no Asset Management page. Only approved requests are received and issued.";
                    return RedirectToAction(nameof(Index));
                }
                var demoUser = _access.CurrentUser;
                demoVm.SignerFullName = demoUser?.EmployeeName ?? demoUser?.UserName ?? string.Empty;
                demoVm.SignerPosition = demoUser?.EmployeePosition ?? string.Empty;
                demoVm.SignerCompany = demoUser?.CompanyName ?? string.Empty;
                return View(demoVm);
            }

            var vm = await _am.GetDetailsAsync(id);
            if (vm == null)
            {
                TempData["ErrorMessage"] = "That request is not in Asset Management. Only approved requests are.";
                return RedirectToAction(nameof(Index));
            }

            var user = _access.CurrentUser;
            vm.SignerFullName = user?.EmployeeName ?? user?.UserName ?? string.Empty;
            vm.SignerPosition = user?.EmployeePosition ?? string.Empty;
            vm.SignerCompany = user?.CompanyName ?? string.Empty;
            return View(vm);
        }

        /// <summary>Printable receiving/issue summary for one approved request (browser print → PDF), demo-aware.</summary>
        [HttpGet]
        public async Task<IActionResult> Print(int id)
        {
            var (denied, _) = await GuardAsync();
            if (denied != null) return denied;

            if (AssetDemoService.IsDemoId(id) && _demo.IsEnabled)
            {
                var demoVm = BuildDemoFulfill(id);
                if (demoVm == null)
                {
                    TempData["ErrorMessage"] = "That demo request is not approved, so it has no Asset Management page. Only approved requests are received and issued.";
                    return RedirectToAction(nameof(Index));
                }
                return View(demoVm);
            }

            var vm = await _am.GetDetailsAsync(id);
            if (vm == null)
            {
                TempData["ErrorMessage"] = "That request is not in Asset Management. Only approved requests are.";
                return RedirectToAction(nameof(Index));
            }
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Receive(ReceiveInput input)
        {
            var (denied, actor) = await GuardAsync();
            if (denied != null) return denied;

            if (AssetDemoService.IsDemoId(input.AssetRequestId) && _demo.IsEnabled)
            {
                var unit = input.Units?.FirstOrDefault(u => u.Receive);
                if (unit == null || string.IsNullOrWhiteSpace(unit.SerialNumber))
                    TempData["ErrorMessage"] = "Demo: tick a unit and enter its serial number before receiving it.";
                else
                {
                    var st = LoadDemoState(input.AssetRequestId);
                    st.Received = true; st.Serial = unit.SerialNumber.Trim();
                    st.Name = unit.Name; st.Model = unit.ModelNumber;
                    SaveDemoState(input.AssetRequestId, st);
                    TempData["SuccessMessage"] = "Demo: unit received. Nothing was saved to the database.";
                }
                return RedirectToAction(nameof(Fulfill), new { id = input.AssetRequestId });
            }

            var result = await _am.ReceiveAsync(input, actor!);
            Flash(result);
            return RedirectToAction(nameof(Fulfill), new { id = input.AssetRequestId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueLengthLimit = 9_000_000)]   // an uploaded signature image is sent as text (up to 8 MB), above the 4 MB form default
        public async Task<IActionResult> Issue(IssueInput input)
        {
            var (denied, actor) = await GuardAsync();
            if (denied != null) return denied;

            if (AssetDemoService.IsDemoId(input.AssetRequestId) && _demo.IsEnabled)
            {
                var st = LoadDemoState(input.AssetRequestId);
                if (!st.Received)
                    TempData["ErrorMessage"] = "Demo: receive the unit before issuing it.";
                else if (string.IsNullOrWhiteSpace(input.SignatureData))
                    TempData["ErrorMessage"] = "Demo: the receiver's signature is required to issue.";
                else
                {
                    st.Issued = true; st.ReceiverName = input.ReceiverName;
                    SaveDemoState(input.AssetRequestId, st);
                    TempData["SuccessMessage"] = "Demo: unit issued. Nothing was saved to the database.";
                }
                return RedirectToAction(nameof(Fulfill), new { id = input.AssetRequestId });
            }

            var result = await _am.IssueAsync(input, actor!);
            Flash(result);
            if (result.Success) await _notify.NotifyIssuedAsync(result);
            return RedirectToAction(nameof(Fulfill), new { id = input.AssetRequestId });
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Return(ReturnInput input)
        {
            var (denied, actor) = await GuardAsync();
            if (denied != null) return denied;

            if (AssetDemoService.IsDemoId(input.AssetRequestId) && _demo.IsEnabled)
            {
                var st = LoadDemoState(input.AssetRequestId);
                if (!st.Issued)
                    TempData["ErrorMessage"] = "Demo: issue the new unit before taking the old asset back.";
                else
                {
                    st.Returned = true; st.Decision = input.Decision;
                    SaveDemoState(input.AssetRequestId, st);
                    TempData["SuccessMessage"] = "Demo: old asset taken back. Nothing was saved to the database.";
                }
                return RedirectToAction(nameof(Fulfill), new { id = input.AssetRequestId });
            }

            var result = await _am.ReturnAsync(input, actor!);
            Flash(result);
            return RedirectToAction(nameof(Fulfill), new { id = input.AssetRequestId });
        }

        // ── Demo data (session only, never the database) ───────────────────────

        private sealed class DemoAmState
        {
            public bool Received;
            public bool Issued;
            public bool Returned;
            public string? Serial;
            public string? ReceiverName;
            public string? Decision;
            public string? Name;
            public string? Model;
        }

        private DemoAmState LoadDemoState(int id)
        {
            var raw = HttpContext.Session.GetString($"AssetDemoAm:{id}");
            if (string.IsNullOrEmpty(raw))
            {
                // Seed one demo request already received, so the Receive and Issue queues are
                // both populated in demo mode: DEMO-0008 (Replacement) waits in To Issue with its
                // unit in stock; DEMO-0019 (New) waits in To Receive.
                if (id == -8) return new DemoAmState { Received = true, Serial = "DEMO-SN-0008" };
                return new DemoAmState();
            }
            var p = raw.Split('|');
            string At(int i) => p.Length > i ? p[i] : string.Empty;
            return new DemoAmState
            {
                Received = At(0) == "1",
                Issued = At(1) == "1",
                Returned = At(2) == "1",
                Serial = At(3),
                ReceiverName = At(4),
                Decision = At(5),
                Name = At(6),
                Model = At(7)
            };
        }

        private void SaveDemoState(int id, DemoAmState st)
        {
            string Clean(string? v) => (v ?? string.Empty).Replace("|", "/").Trim();
            HttpContext.Session.SetString($"AssetDemoAm:{id}", string.Join("|",
                st.Received ? "1" : "0", st.Issued ? "1" : "0", st.Returned ? "1" : "0",
                Clean(st.Serial), Clean(st.ReceiverName), Clean(st.Decision), Clean(st.Name), Clean(st.Model)));
        }

        private static string DemoStage(AssetRequestViewModel r, DemoAmState st)
        {
            if (!st.Received) return FulfillmentStage.ToReceive;
            if (!st.Issued) return FulfillmentStage.ToIssue;
            if (r.IsReplacement && !st.Returned) return FulfillmentStage.ToRetrieve;
            return FulfillmentStage.Completed;
        }

        private FulfillmentRow DemoRow(AssetRequestViewModel r)
        {
            var st = LoadDemoState(r.AssetRequestId);
            int required = r.Items.Sum(i => i.DecidedQuantity ?? i.RequestedQuantity);
            int replaceLines = r.Items.Count(i => i.ReplacesItemId.HasValue);
            return new FulfillmentRow
            {
                AssetRequestId = r.AssetRequestId,
                RequestNumber = r.RequestNumber,
                RequestType = r.RequestType,
                RequesterName = r.RequesterName,
                DepartmentName = r.DepartmentName,
                BranchName = r.BranchName,
                CompanyName = r.CompanyName,
                ItemSummary = string.Join(", ", r.Items.Select(i => i.DecidedDescription ?? i.RequestedDescription).Distinct()),
                ApprovedDate = r.CompletedDate,
                RequiredUnits = required,
                ReceivedUnits = st.Received ? required : 0,
                IssuedUnits = st.Issued ? required : 0,
                ReplaceLines = replaceLines,
                ReturnedLines = st.Returned ? replaceLines : 0,
                Stage = DemoStage(r, st)
            };
        }

        private List<FulfillmentRow> DemoRows() =>
            _demo.All().Where(r => r.Status == AssetRequestStatus.Approved).Select(DemoRow).ToList();

        private FulfillmentCounts DemoCounts()
        {
            var counts = new FulfillmentCounts();
            foreach (var row in DemoRows())
            {
                switch (row.Stage)
                {
                    case FulfillmentStage.ToReceive: counts.ToReceive++; break;
                    case FulfillmentStage.ToIssue: counts.ToIssue++; break;
                    case FulfillmentStage.ToRetrieve: counts.ToRetrieve++; break;
                    case FulfillmentStage.Completed: counts.Completed++; break;
                }
            }
            return counts;
        }

        private FulfillmentDetailsViewModel? BuildDemoFulfill(int id)
        {
            var request = _demo.Get(id);
            if (request == null || request.Status != AssetRequestStatus.Approved) return null;

            var st = LoadDemoState(id);
            var vm = new FulfillmentDetailsViewModel
            {
                Request = request,
                Stage = DemoStage(request, st)
            };
            foreach (var i in request.Items)
            {
                var line = new FulfillmentLineView
                {
                    AssetRequestItemId = i.AssetRequestItemId,
                    Description = i.DecidedDescription ?? i.RequestedDescription,
                    Model = i.DecidedModel ?? i.RequestedModel,
                    Quantity = i.DecidedQuantity ?? i.RequestedQuantity,
                    Amount = i.DecidedAmount,
                    CategoryName = i.RequestedCategoryName,
                    ReplacesItemId = i.ReplacesItemId,
                    ReplacesName = i.ReplacesItemName,
                    ReplacesSerial = i.ReplacesSerialNumber,
                    ReplacesModel = i.ReplacesModelNumber
                };
                if (st.Received)
                {
                    line.Units.Add(new FulfillmentUnitView
                    {
                        UnitId = 900000 + Math.Abs(id),
                        AssetRequestItemId = i.AssetRequestItemId,
                        ItemId = 800000 + Math.Abs(id),
                        ItemName = string.IsNullOrWhiteSpace(st.Name) ? line.Description : st.Name,
                        SerialNumber = st.Serial,
                        ModelNumber = string.IsNullOrWhiteSpace(st.Model) ? line.Model : st.Model,
                        Status = st.Issued ? "Issued" : "InStock",
                        CreatedItem = true,
                        ReceivedAt = request.CreatedDate,
                        ReceivedByName = "Demo IT",
                        IssuedAt = st.Issued ? DateTime.Now : null,
                        IssuedByName = st.Issued ? "Demo IT" : null,
                        IssuedToName = st.Issued ? (st.ReceiverName ?? request.RequesterName) : null,
                        SetCode = $"DEMO-{Math.Abs(id):0000}",
                        HasSignature = st.Issued
                    });
                }
                if (st.Returned)
                {
                    line.Return = new FulfillmentReturnView
                    {
                        ReturnId = 1,
                        ItemId = 800000 + Math.Abs(id),
                        Decision = string.IsNullOrWhiteSpace(st.Decision) ? "Keep" : st.Decision!,
                        ReturnedAt = DateTime.Now,
                        ReceivedByName = "Demo IT",
                        ReturnedByName = request.RequesterName,
                        RecipientName = st.ReceiverName
                    };
                }
                vm.Lines.Add(line);
            }
            return vm;
        }

        private void Flash(FulfillmentResult result)
        {
            if (result.Success) TempData["SuccessMessage"] = result.Message;
            else TempData["ErrorMessage"] = result.Error;
        }

        // ── History ──────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> History(string? search, int page = 1)
        {
            var (denied, _) = await GuardAsync();
            if (denied != null) return denied;

            if (_demo.IsEnabled)
            {
                var all = DemoRows().Where(r => r.Stage == FulfillmentStage.Completed);
                if (!string.IsNullOrWhiteSpace(search))
                {
                    string q = search.Trim();
                    all = all.Where(r => r.RequestNumber.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || r.RequesterName.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || r.ItemSummary.Contains(q, StringComparison.OrdinalIgnoreCase));
                }
                var demoRows = all.OrderByDescending(r => r.ApprovedDate).ToList();
                int demoTotalPages = demoRows.Count == 0 ? 1 : (int)Math.Ceiling(demoRows.Count / (double)HistoryPageSize);
                int demoPage = Math.Max(1, Math.Min(page, demoTotalPages));
                return View(new AssetManagementHistoryViewModel
                {
                    Rows = demoRows.Skip((demoPage - 1) * HistoryPageSize).Take(HistoryPageSize).ToList(),
                    Search = search,
                    Page = demoPage,
                    TotalPages = demoTotalPages,
                    TotalCount = demoRows.Count
                });
            }

            var (rows, total) = await _am.GetHistoryAsync(search, page, HistoryPageSize);
            int totalPages = total == 0 ? 1 : (int)Math.Ceiling(total / (double)HistoryPageSize);
            return View(new AssetManagementHistoryViewModel
            {
                Rows = rows,
                Search = search,
                Page = Math.Max(1, Math.Min(page, totalPages)),
                TotalPages = totalPages,
                TotalCount = total
            });
        }
    }
}
