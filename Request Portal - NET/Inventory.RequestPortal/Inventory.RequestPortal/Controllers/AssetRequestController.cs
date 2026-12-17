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
    /// Asset Requests: IT review, Manager approval and Comptroller approval of New Item and
    /// Replacement requests. Requests are submitted on the Yakult Systems Portal and land in
    /// dbo.AssetRequest; this controller is the processing side. Cartridge authorization is a
    /// separate flow (AuthorizationController) and is not touched by anything here.
    /// </summary>
    [RequireLogin]
    public class AssetRequestController : Controller
    {
        private const int HistoryPageSize = 20;

        private static readonly HashSet<string> CartridgeApproverPositions =
            new(StringComparer.OrdinalIgnoreCase)
            {
                "ACCOUNT COORDINATOR", "ACTING ACCOUNT COORDINATOR", "ASST. COORDINATOR", "LADY COORDINATOR",
                "ACTING JR. ASST. MANAGER", "ASST. MANAGER", "JR. ASST. MANAGER", "SUPERVISOR", "MANAGER", "COORDINATOR"
            };

        private readonly IAssetRequestWebRepository _repo;
        private readonly IAssetAccessService _access;
        private readonly IAssetNotificationService _notify;
        private readonly IAssetDemoService _demo;
        private readonly ILogger<AssetRequestController> _logger;

        public AssetRequestController(
            IAssetRequestWebRepository repo,
            IAssetAccessService access,
            IAssetNotificationService notify,
            IAssetDemoService demo,
            ILogger<AssetRequestController> logger)
        {
            _repo = repo;
            _access = access;
            _notify = notify;
            _demo = demo;
            _logger = logger;
        }

        // ── Common ───────────────────────────────────────────────────────────

        /// <summary>Sets the ViewBag flags that _MasterNav and the page header rely on.</summary>
        private void SetCommonViewBag(UserSessionModel? user)
        {
            ViewBag.CurrentUserName = user?.UserName;
            ViewBag.IsLoggedIn      = user?.IsLoggedIn ?? false;
            ViewBag.IsApprover      = user != null
                                      && !string.IsNullOrWhiteSpace(user.EmployeePosition)
                                      && CartridgeApproverPositions.Contains(user.EmployeePosition.Trim());
            ViewBag.IsDeveloper     = user?.IsDeveloper ?? false;
            ViewBag.IsAdmin         = user?.IsAdmin ?? false;
            ViewBag.IsITStaff       = user?.IsITStaff ?? false;
            ViewBag.IsITDepartment  = user?.IsITDepartment ?? false;
            ViewBag.AssetDemo       = _demo.IsEnabled;
            ViewBag.CanAssetDemo    = _demo.CanUse;
        }

        private const string DemoReadOnlyMessage = "This is demo data, so it cannot be changed. Exit demo data to work on real requests.";

        /// <summary>Switches "View demo data" on or off (developer accounts only).</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public IActionResult SetDemoMode(bool enabled, string? returnUrl = null)
        {
            if (!_demo.CanUse) return StatusCode(StatusCodes.Status403Forbidden);
            _demo.SetEnabled(enabled);
            return !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction(nameof(Index));
        }

        private static string NormalizeRole(string? role)
        {
            string r = (role ?? string.Empty).Trim().ToLowerInvariant();
            return r is AssetRole.Supervisor or AssetRole.IT or AssetRole.Manager or AssetRole.ITSecretary or AssetRole.ITManager or AssetRole.Materials or AssetRole.Comptroller ? r : string.Empty;
        }

        private static string? FirstAllowedRole(AssetAccessInfo access)
        {
            if (access.CanUse(AssetRole.IT)) return AssetRole.IT;
            if (access.CanUse(AssetRole.Supervisor)) return AssetRole.Supervisor;
            if (access.CanUse(AssetRole.Manager)) return AssetRole.Manager;
            if (access.CanUse(AssetRole.ITManager)) return AssetRole.ITManager;
            if (access.CanUse(AssetRole.ITSecretary)) return AssetRole.ITSecretary;
            if (access.CanUse(AssetRole.Materials)) return AssetRole.Materials;
            if (access.CanUse(AssetRole.Comptroller)) return AssetRole.Comptroller;
            return null;
        }

        /// <summary>Whether the user may open this request (read only).</summary>
        private static bool CanView(AssetActor actor, AssetAccessInfo access, AssetRequestViewModel r)
        {
            if (access.SeesAll) return true;
            if (actor.EmployeeId.HasValue && r.RequesterEmpId == actor.EmployeeId.Value) return true;
            if ((access.IsSupervisor || access.IsManager) && actor.CompanyId == r.ComId && actor.BranchId == r.BranchId && actor.DepartmentId == r.DepartmentId) return true;
            // The Materials queue is company-wide (GetQueueAsync), so a Materials signer must also be able to open those requests.
            if (access.IsMaterials && r.Status == AssetRequestStatus.PendingMaterials) return true;
            return r.Approvals.Any(a => a.ApproverUserId == actor.UserId);
        }

        // ── Landing ──────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var actor = _access.BuildActor();
            SetCommonViewBag(_access.CurrentUser);
            var access = await _access.GetAccessAsync();

            var vm = new AssetRequestIndexViewModel { Access = access };
            if (_demo.IsEnabled)
            {
                var (dsup, dit, dmgr, dcomp, ditm, dsec, dmat) = _demo.PendingCounts();
                vm.PendingSupervisor = dsup; vm.PendingIT = dit; vm.PendingManager = dmgr; vm.PendingComptroller = dcomp;
                vm.PendingITManager = ditm; vm.PendingITSecretary = dsec; vm.PendingMaterials = dmat;
            }
            else if (actor != null && access.HasAnyRole)
            {
                var (sup, it, mgr, comp) = await _repo.GetPendingCountsAsync(actor, access);
                vm.PendingSupervisor = sup;
                vm.PendingIT = it;
                vm.PendingManager = mgr;
                vm.PendingComptroller = comp;
                vm.PendingITManager = await _repo.GetQueueCountAsync(AssetRole.ITManager, actor, access);
                vm.PendingITSecretary = await _repo.GetQueueCountAsync(AssetRole.ITSecretary, actor, access);
                vm.PendingMaterials = await _repo.GetQueueCountAsync(AssetRole.Materials, actor, access);
            }

            return View(vm);
        }

        // ── Queues ───────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Queue(string? role, int? selectedId = null)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            SetCommonViewBag(_access.CurrentUser);

            string r = NormalizeRole(role);
            if (r.Length == 0) r = FirstAllowedRole(access) ?? string.Empty;
            if (r.Length == 0 || !access.CanUse(r) || actor == null)
            {
                TempData["ErrorMessage"] = "You do not have access to that asset request queue.";
                return RedirectToAction(nameof(Index));
            }

            var pending = _demo.IsEnabled ? _demo.Queue(r) : await _repo.GetQueueAsync(r, actor, access);
            ViewBag.SelectedId = selectedId;
            return View(new AssetQueueViewModel { Role = r, Pending = pending });
        }

        // ── Details ──────────────────────────────────────────────────────────

        /// <summary>
        /// Loads a request for the signed-in user and works out which step they can act on.
        /// Returns a redirect/404 result instead of a model when they may not open it.
        /// </summary>
        private async Task<(AssetRequestDetailsViewModel? Model, IActionResult? Denied)> BuildDetailsAsync(int id, string? role)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            var user = _access.CurrentUser;
            SetCommonViewBag(user);
            if (actor == null) return (null, RedirectToAction("Login", "Account"));

            bool isDemo = AssetDemoService.IsDemoId(id);
            var request = isDemo ? _demo.Get(id) : await _repo.GetByIdAsync(id, includeSignatures: true);
            if (request == null) return (null, NotFound());

            if (!isDemo && !CanView(actor, access, request))
            {
                TempData["ErrorMessage"] = "You do not have access to that request.";
                return (null, RedirectToAction(nameof(Index)));
            }

            // Work out which step the user is acting on. A notification deep link carries no role.
            string r = NormalizeRole(role);
            if (r.Length == 0)
            {
                foreach (var candidate in new[] { AssetRole.Supervisor, AssetRole.Manager, AssetRole.ITSecretary, AssetRole.IT, AssetRole.ITManager, AssetRole.Materials, AssetRole.Comptroller })
                {
                    if (access.CanUse(candidate) && AssetRole.StatusFor(candidate) == request.Status) { r = candidate; break; }
                }
            }

            bool canAct = false;
            string? reason = null;
            if (r.Length > 0 && access.CanUse(r))
            {
                if (request.Status != AssetRole.StatusFor(r))
                    reason = $"This request is currently: {request.StatusDisplay}.";
                else if (!isDemo && actor.EmployeeId.HasValue && request.RequesterEmpId.HasValue && actor.EmployeeId.Value == request.RequesterEmpId.Value)
                    reason = "You cannot act on your own request.";
                else if (!isDemo && r == AssetRole.Supervisor && !actor.IsDeveloper
                         && !(actor.CompanyId == request.ComId && actor.BranchId == request.BranchId && actor.DepartmentId == request.DepartmentId))
                    reason = "This request belongs to a different department.";
                else if (!isDemo && r == AssetRole.Manager && !actor.IsDeveloper && !access.IsITManager
                         && !(actor.CompanyId == request.ComId && actor.BranchId == request.BranchId && actor.DepartmentId == request.DepartmentId))
                    reason = "This request belongs to a different department.";
                else
                    canAct = true;
            }

            var vm = new AssetRequestDetailsViewModel
            {
                Request = request,
                Access = access,
                ActingRole = r,
                CanAct = canAct,
                CannotActReason = reason,
                SignerFullName = user!.IsDeveloper ? "Information Technology Department" : (user.EmployeeName ?? string.Empty),
                SignerPosition = user.IsDeveloper ? string.Empty : (user.EmployeePosition ?? string.Empty),
                SignerCompany = user.IsDeveloper ? string.Empty : (user.CompanyName ?? string.Empty),
                SignerBranch = user.IsDeveloper ? string.Empty : (user.BranchName ?? string.Empty)
            };

            if (canAct && r == AssetRole.IT)
            {
                vm.ChainReady = isDemo || await _repo.SupportsApprovalChainAsync();
                if (request.IsReplacement) vm.Conditions = await _repo.GetConditionsAsync();
            }

            return (vm, null);
        }

        /// <summary>Full page for one request (notification links, history, direct links).</summary>
        [HttpGet]
        public async Task<IActionResult> Details(int id, string? role)
        {
            var (vm, denied) = await BuildDetailsAsync(id, role);
            if (denied != null) return denied;
            return View(vm);
        }

        /// <summary>Right-hand panel of the queue. The queue loads this with fetch(), like the cartridge queue.</summary>
        [HttpGet]
        public async Task<IActionResult> DetailsPanel(int id, string? role)
        {
            var (vm, denied) = await BuildDetailsAsync(id, role);
            if (denied != null) return denied is NotFoundResult ? NotFound() : StatusCode(StatusCodes.Status403Forbidden);
            return PartialView("_AssetDetailsPanel", vm);
        }

        /// <summary>Polled by the queue every few seconds to spot new and finished requests.</summary>
        [HttpGet]
        public async Task<IActionResult> PendingStatus(string? role)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            string r = NormalizeRole(role);
            if (actor == null || r.Length == 0 || !access.CanUse(r)) return Json(Array.Empty<object>());

            var pending = _demo.IsEnabled ? _demo.Queue(r) : await _repo.GetQueueAsync(r, actor, access);
            return Json(pending.Select(p => new { requestId = p.AssetRequestId, type = p.RequestType, number = p.RequestNumber }));
        }
        // ── IT review ────────────────────────────────────────────────────────

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueLengthLimit = 9_000_000)]   // an uploaded signature image is sent as text (up to 8 MB), above the 4 MB form default
        public async Task<IActionResult> SaveItDecision(AssetItDecisionInput input)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            if (actor == null) return RedirectToAction("Login", "Account");

            if (AssetDemoService.IsDemoId(input.AssetRequestId))
            {
                TempData["ErrorMessage"] = DemoReadOnlyMessage;
                return RedirectToAction(nameof(Queue), new { role = AssetRole.IT });
            }

            var result = await _repo.SaveItDecisionAsync(input, actor, access);
            if (!result.Success)
            {
                TempData["ErrorMessage"] = result.Error;
                return RedirectToAction(nameof(Details), new { id = input.AssetRequestId, role = string.Equals(input.Role, AssetRole.ITSecretary, StringComparison.OrdinalIgnoreCase) ? AssetRole.ITSecretary : AssetRole.IT });
            }

            _logger.LogInformation("[AssetRequest] User {UserId} completed IT review of {Number} -> {Status}",
                actor.UserId, result.RequestNumber, result.NewStatus);
            await NotifyAsync(result, actor);

            string queueRole = string.Equals(input.Role, AssetRole.ITSecretary, StringComparison.OrdinalIgnoreCase) ? AssetRole.ITSecretary : AssetRole.IT;
            TempData["SuccessMessage"] = $"{result.RequestNumber} reviewed. It is now: {AssetRequestStatus.Display(result.NewStatus)}.";
            return RedirectToAction(nameof(Queue), new { role = queueRole });
        }

        // ── Approve (Manager / Comptroller) ──────────────────────────────────

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueLengthLimit = 9_000_000)]   // an uploaded signature image is sent as text (up to 8 MB), above the 4 MB form default
        public async Task<IActionResult> Approve(AssetApproveInput input)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            if (actor == null) return RedirectToAction("Login", "Account");

            string role = NormalizeRole(input.Role);
            input.Role = role;

            if (AssetDemoService.IsDemoId(input.AssetRequestId))
            {
                TempData["ErrorMessage"] = DemoReadOnlyMessage;
                return RedirectToAction(nameof(Queue), new { role });
            }

            var result = await _repo.ApproveAsync(input, actor, access);
            if (!result.Success)
            {
                TempData["ErrorMessage"] = result.Error;
                return RedirectToAction(nameof(Details), new { id = input.AssetRequestId, role });
            }

            _logger.LogInformation("[AssetRequest] User {UserId} signed {Number} as {Role} -> {Status}",
                actor.UserId, result.RequestNumber, role, result.NewStatus);
            await NotifyAsync(result, actor);

            TempData["SuccessMessage"] = result.NewStatus switch
            {
                AssetRequestStatus.Approved => $"{result.RequestNumber} approved and signed. PR {input.PurchaseRequestNo?.Trim()} is recorded. This was the final approval.",
                AssetRequestStatus.PendingMaterials => $"{result.RequestNumber} approved and signed. It now goes to Materials for the purchase request.",
                AssetRequestStatus.PendingManager => $"{result.RequestNumber} approved and signed. It now goes to the department Manager.",
                AssetRequestStatus.PendingIT => $"{result.RequestNumber} approved and signed. It now goes to IT for review.",
                AssetRequestStatus.PendingITManager => $"{result.RequestNumber} approved and signed. It now goes to the IT Manager.",
                AssetRequestStatus.PendingComptroller => $"{result.RequestNumber} approved and signed. It now goes to the Comptroller for the final approval.",
                _ => $"{result.RequestNumber} approved and signed."
            };
            return RedirectToAction(nameof(Queue), new { role });
        }

        // ── Reject ───────────────────────────────────────────────────────────

        [HttpPost]
        [ValidateAntiForgeryToken]
        [RequestFormLimits(ValueLengthLimit = 9_000_000)]   // an uploaded signature image is sent as text (up to 8 MB), above the 4 MB form default
        public async Task<IActionResult> Reject(AssetRejectInput input)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            if (actor == null) return RedirectToAction("Login", "Account");

            string role = NormalizeRole(input.Role);
            input.Role = role;

            if (AssetDemoService.IsDemoId(input.AssetRequestId))
            {
                TempData["ErrorMessage"] = DemoReadOnlyMessage;
                return RedirectToAction(nameof(Queue), new { role });
            }

            var result = await _repo.RejectAsync(input, actor, access);
            if (!result.Success)
            {
                TempData["ErrorMessage"] = result.Error;
                return RedirectToAction(nameof(Details), new { id = input.AssetRequestId, role });
            }

            _logger.LogInformation("[AssetRequest] User {UserId} rejected {Number} at step {Role}",
                actor.UserId, result.RequestNumber, role);
            await NotifyAsync(result, actor);

            TempData["SuccessMessage"] = $"{result.RequestNumber} rejected.";
            return RedirectToAction(nameof(Queue), new { role });
        }

        private async Task NotifyAsync(AssetStepResult result, AssetActor actor)
        {
            var request = await _repo.GetByIdAsync(result.AssetRequestId, includeSignatures: false);
            if (request != null) await _notify.NotifyAfterStepAsync(request, result, actor.Name);
        }

        // ── Printable copy ───────────────────────────────────────────────────

        /// <summary>Printable copy of a fully approved request, with both signatures.</summary>
        [HttpGet]
        public async Task<IActionResult> Print(int id)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            if (actor == null) return RedirectToAction("Login", "Account");

            var request = AssetDemoService.IsDemoId(id) ? _demo.Get(id) : await _repo.GetByIdAsync(id, includeSignatures: true);
            if (request == null) return NotFound();

            if (!AssetDemoService.IsDemoId(id) && !CanView(actor, access, request))
            {
                TempData["ErrorMessage"] = "You do not have access to that request.";
                return RedirectToAction(nameof(Index));
            }
            if (request.Status != AssetRequestStatus.Approved)
            {
                TempData["ErrorMessage"] = "Only approved requests can be printed.";
                return RedirectToAction(nameof(Details), new { id });
            }

            return View(request);
        }

        /// <summary>
        /// Optional preview of the printed copy, shown in a collapsible panel beside the queue. Any status can be
        /// previewed: steps that have not happened yet show empty signature slots and a PREVIEW watermark.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> Preview(int id)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            if (actor == null) return RedirectToAction("Login", "Account");

            bool isDemo = AssetDemoService.IsDemoId(id);
            var request = isDemo ? _demo.Get(id) : await _repo.GetByIdAsync(id, includeSignatures: true);
            if (request == null) return NotFound();
            if (!isDemo && !CanView(actor, access, request)) return StatusCode(StatusCodes.Status403Forbidden);

            return View(request);
        }

        // ── History ──────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> History(string? search, string? status, int page = 1)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            SetCommonViewBag(_access.CurrentUser);
            if (actor == null) return RedirectToAction("Login", "Account");

            var (items, total) = _demo.IsEnabled
                ? _demo.History(search, status, page, HistoryPageSize)
                : await _repo.GetHistoryAsync(actor, access, search, status, page, HistoryPageSize);
            int totalPages = total == 0 ? 1 : (int)Math.Ceiling(total / (double)HistoryPageSize);

            return View(new AssetHistoryViewModel
            {
                Items = items,
                Search = search,
                Status = status,
                Page = Math.Max(1, Math.Min(page, totalPages)),
                TotalPages = totalPages,
                TotalCount = total,
                Access = access
            });
        }

        [HttpGet]
        public async Task<IActionResult> ExportHistoryCsv(string? search, string? status)
        {
            var actor = _access.BuildActor();
            var access = await _access.GetAccessAsync();
            if (actor == null) return RedirectToAction("Login", "Account");

            var (items, _) = _demo.IsEnabled
                ? _demo.History(search, status, 1, 5000)
                : await _repo.GetHistoryAsync(actor, access, search, status, 1, 5000);

            var headers = new[]
            {
                "Request No", "Type", "Status", "Requester", "Department", "Branch", "Company",
                "Requested Item", "Decided Item", "Date Requested", "Date Completed", "Rejection Reason"
            };
            var rows = items.Select(r => (IEnumerable<object?>)new object?[]
            {
                r.RequestNumber, r.RequestType, r.StatusDisplay, r.RequesterName, r.DepartmentName, r.BranchName, r.CompanyName,
                string.Join("; ", r.Items.Select(i => $"{i.RequestedDescription} x{i.RequestedQuantity}")),
                string.Join("; ", r.Items.Where(i => i.HasDecision).Select(i => $"{i.DecidedDescription} x{i.DecidedQuantity}")),
                r.CreatedDate.ToString("yyyy-MM-dd HH:mm"),
                r.CompletedDate?.ToString("yyyy-MM-dd HH:mm"),
                r.RejectionReason
            });

            var csv = CsvExportExtensions.ToCsvBytes(headers, rows);
            return File(csv, "text/csv", $"asset-requests-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
        }
    }
}
