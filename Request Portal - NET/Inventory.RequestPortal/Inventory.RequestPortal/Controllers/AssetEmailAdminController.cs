using Microsoft.AspNetCore.Mvc;
using Inventory.RequestPortal.Filters;
using Inventory.RequestPortal.Models;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Repositories;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.Controllers
{
    /// <summary>
    /// Email Notifications: the pages an administrator uses to check and switch on the emails that tell approvers a
    /// request is waiting for them. Preview the emails, send a test, see who has no address, read the send log.
    /// Administrators only (a developer account or the Admin role). Everyone else is turned away.
    /// </summary>
    [RequireLogin]
    public class AssetEmailAdminController : Controller
    {
        private const int LogPageSize = 25;

        private readonly IAssetEmailRepository _repo;
        private readonly IAssetEmailService _email;
        private readonly IAssetAccessService _access;
        private readonly IConfiguration _configuration;

        public AssetEmailAdminController(
            IAssetEmailRepository repo,
            IAssetEmailService email,
            IAssetAccessService access,
            IConfiguration configuration)
        {
            _repo = repo;
            _email = email;
            _access = access;
            _configuration = configuration;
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

        /// <summary>Null for an administrator; otherwise where to send the person.</summary>
        private IActionResult? Guard(out UserSessionModel? user)
        {
            user = _access.CurrentUser;
            SetCommonViewBag(user);
            if (user == null || !user.IsLoggedIn) return RedirectToAction("Login", "Account");
            if (!user.IsAdmin || user.IsDepartmentAccountSession)
            {
                TempData["ErrorMessage"] = "Email Notifications is for administrators.";
                return RedirectToAction("Index", "PortalHub");
            }
            return null;
        }

        // ── Overview: the switch, the mail setup and who would be emailed ───

        [HttpGet]
        public async Task<IActionResult> Index(string? filter)
        {
            var denied = Guard(out _);
            if (denied != null) return denied;

            string f = filter is "missing" or "branch" ? filter : "all";
            var vm = new AssetEmailOverviewViewModel
            {
                Ready = await _repo.IsReadyAsync(),
                ConfigEnabled = _configuration.GetValue<bool>("AssetEmail:Enabled"),
                SmtpConfigured = _email.IsSmtpConfigured,
                BaseUrl = _configuration["BaseUrl"] ?? string.Empty,
                Filter = f
            };
            vm.EnabledSetting = await _repo.GetEnabledSettingAsync();
            vm.Enabled = vm.EnabledSetting ?? vm.ConfigEnabled;
            vm.Summary = await _repo.GetSummaryAsync(7);
            vm.SystemsPortal = await _repo.GetPortalHealthAsync("SystemsPortal", 7);

            var everyone = await _repo.GetCoverageAsync("all");
            vm.TotalPeople = everyone.Count;
            vm.OwnAddress = everyone.Count(x => x.Source == "Own");
            vm.BranchAddress = everyone.Count(x => x.Source == "Branch");
            vm.NoAddress = everyone.Count(x => x.Source == "None");
            vm.People = f == "missing" ? everyone.Where(x => x.Source == "None").ToList()
                      : f == "branch" ? everyone.Where(x => x.Source == "Branch").ToList()
                      : everyone;
            return View(vm);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetEnabled(bool enabled)
        {
            var denied = Guard(out var user);
            if (denied != null) return denied;

            if (!await _repo.IsReadyAsync())
            {
                TempData["ErrorMessage"] = "Run Migration_AssetEmail_CreateTables.sql first. The switch and the log are stored in the database.";
                return RedirectToAction(nameof(Index));
            }
            if (enabled && !_email.IsSmtpConfigured)
            {
                TempData["ErrorMessage"] = "Email cannot be switched on yet: the Smtp section (Host and From) is not set in this portal's settings.";
                return RedirectToAction(nameof(Index));
            }

            await _repo.SetEnabledAsync(enabled, user!.UserId);
            TempData["SuccessMessage"] = enabled
                ? "Email notifications are ON. Approvers are emailed when a request reaches them."
                : "Email notifications are OFF. Approvers get the bell notification only. The IT support mailbox still gets its request-form email; this switch does not control it.";
            return RedirectToAction(nameof(Index));
        }

        // ── Log ──────────────────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Log(string? status, string? search, int page = 1)
        {
            var denied = Guard(out _);
            if (denied != null) return denied;

            var vm = new AssetEmailLogViewModel { Ready = await _repo.IsReadyAsync(), Status = status, Search = search };
            if (vm.Ready)
            {
                var (rows, total) = await _repo.GetLogAsync(status, search, page, LogPageSize);
                vm.Rows = rows;
                vm.TotalCount = total;
                vm.TotalPages = total == 0 ? 1 : (int)Math.Ceiling(total / (double)LogPageSize);
                vm.Page = Math.Max(1, Math.Min(page, vm.TotalPages));
            }
            return View(vm);
        }

        // ── Preview and test ─────────────────────────────────────────────────

        [HttpGet]
        public async Task<IActionResult> Preview()
        {
            var denied = Guard(out _);
            if (denied != null) return denied;

            var vm = new AssetEmailPreviewViewModel { Ready = await _repo.IsReadyAsync(), SmtpConfigured = _email.IsSmtpConfigured };
            foreach (var (type, label) in AssetEmailWording.Kinds)
            {
                var sample = _email.BuildSample(type);
                if (sample != null) vm.Items.Add(new AssetEmailPreviewItem { Kind = type, Label = label, Subject = sample.Value.Subject });
            }
            return View(vm);
        }

        /// <summary>One sample email as a page, shown in a frame on the Preview page.</summary>
        [HttpGet]
        public IActionResult PreviewHtml(string kind)
        {
            var denied = Guard(out _);
            if (denied != null) return denied;

            var sample = _email.BuildSample(kind ?? string.Empty);
            if (sample == null) return NotFound();
            return Content(sample.Value.Html, "text/html; charset=utf-8");
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SendTest(string kind, string address)
        {
            var denied = Guard(out var user);
            if (denied != null) return denied;

            string? error = await _email.SendTestAsync(kind ?? string.Empty, address ?? string.Empty, user!.UserId, user.EmployeeName ?? user.UserName);
            if (error == null) TempData["SuccessMessage"] = $"A test email was sent to {address?.Trim()}. Check that inbox, and the Log tab.";
            else TempData["ErrorMessage"] = error;
            return RedirectToAction(nameof(Preview));
        }
    }
}
