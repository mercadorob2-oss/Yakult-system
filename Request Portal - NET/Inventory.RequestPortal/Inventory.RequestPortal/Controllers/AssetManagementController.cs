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
        private readonly ILogger<AssetManagementController> _logger;

        public AssetManagementController(
            IAssetManagementRepository am,
            IAssetAccessService access,
            IAssetManagementGate gate,
            IAssetNotificationService notify,
            ILogger<AssetManagementController> logger)
        {
            _am = am;
            _access = access;
            _gate = gate;
            _notify = notify;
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
            if (!_gate.Enabled) return (NotFound(), null);

            var actor = _access.BuildActor();
            if (actor == null) return (RedirectToAction("Login", "Account"), null);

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

            bool ready = await _am.IsReadyAsync();
            return View(new AssetManagementQueueViewModel { Queue = q, Ready = ready, Rows = ready ? await _am.GetQueueAsync(q) : new() });
        }

        // ── One request ──────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Fulfill(int id)
        {
            var (denied, actor) = await GuardAsync();
            if (denied != null) return denied;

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

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Receive(ReceiveInput input)
        {
            var (denied, actor) = await GuardAsync();
            if (denied != null) return denied;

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

            var result = await _am.ReturnAsync(input, actor!);
            Flash(result);
            return RedirectToAction(nameof(Fulfill), new { id = input.AssetRequestId });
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
