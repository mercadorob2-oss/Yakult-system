using System.Net.Mail;
using System.Text.RegularExpressions;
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
    /// request is waiting for them. Overview, preview and test, the send log, and (developer accounts only) the
    /// SMTP settings. Everyone else is turned away.
    /// </summary>
    [RequireLogin]
    public class AssetEmailAdminController : Controller
    {
        private const int LogPageSize = 25;

        // A host name or an IPv4 address: letters, digits, dots and hyphens only.
        private static readonly Regex HostPattern = new(@"^[A-Za-z0-9]([A-Za-z0-9\-\.]{0,251}[A-Za-z0-9])?$", RegexOptions.Compiled);

        private readonly IAssetEmailRepository _repo;
        private readonly IAssetEmailService _email;
        private readonly IAssetAccessService _access;
        private readonly IConfiguration _configuration;
        private readonly ISmtpSettingsProvider _smtp;
        private readonly ISmtpConnectionChecker _checker;

        public AssetEmailAdminController(
            IAssetEmailRepository repo,
            IAssetEmailService email,
            IAssetAccessService access,
            IConfiguration configuration,
            ISmtpSettingsProvider smtp,
            ISmtpConnectionChecker checker)
        {
            _repo = repo;
            _email = email;
            _access = access;
            _configuration = configuration;
            _smtp = smtp;
            _checker = checker;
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

        /// <summary>Null for a developer account; an administrator who is not a developer goes back to the overview.</summary>
        private IActionResult? GuardDeveloper(out UserSessionModel? user)
        {
            var denied = Guard(out user);
            if (denied != null) return denied;
            if (!user!.IsDeveloper)
            {
                TempData["ErrorMessage"] = "The SMTP settings are for developer accounts.";
                return RedirectToAction(nameof(Index));
            }
            return null;
        }

        // ── Overview: the switch, whether it is ready, and who would be emailed ──

        [HttpGet]
        public async Task<IActionResult> Index(string? filter)
        {
            var denied = Guard(out var user);
            if (denied != null) return denied;

            string f = filter is "missing" or "branch" or "own" ? filter : "all";
            var smtp = await _smtp.GetAsync();
            var vm = new AssetEmailOverviewViewModel
            {
                Ready = await _repo.IsReadyAsync(),
                ConfigEnabled = _configuration.GetValue<bool>("AssetEmail:Enabled"),
                Smtp = smtp,
                SmtpConfigured = smtp.IsConfigured,
                IsDeveloper = user!.IsDeveloper,
                BaseUrl = _configuration["BaseUrl"] ?? string.Empty,
                Filter = f
            };
            vm.EnabledSetting = await _repo.GetEnabledSettingAsync();
            vm.Enabled = vm.EnabledSetting ?? vm.ConfigEnabled;
            vm.Summary = await _repo.GetSummaryAsync(7);
            vm.SystemsPortal = await _repo.GetPortalHealthAsync("SystemsPortal", 7);
            if (vm.Ready)
            {
                var (tests, _) = await _repo.GetLogAsync(null, "[TEST]", 1, 1);
                vm.LastTest = tests.FirstOrDefault();
            }

            var everyone = await _repo.GetCoverageAsync("all");
            vm.TotalPeople = everyone.Count;
            vm.OwnAddress = everyone.Count(x => x.Source == "Own");
            vm.BranchAddress = everyone.Count(x => x.Source == "Branch");
            vm.NoAddress = everyone.Count(x => x.Source == "None");
            vm.People = f == "missing" ? everyone.Where(x => x.Source == "None").ToList()
                      : f == "branch" ? everyone.Where(x => x.Source == "Branch").ToList()
                      : f == "own" ? everyone.Where(x => x.Source == "Own").ToList()
                      : everyone;
            vm.Roles = BuildRoleCoverage(everyone);
            vm.Checklist = BuildChecklist(vm);
            return View(vm);
        }

        /// <summary>One bar per approval role: how many people have their own address, a branch mailbox, or nothing.</summary>
        private static List<AssetEmailRoleCoverage> BuildRoleCoverage(List<AssetEmailRecipient> everyone)
        {
            var order = new[] { "Supervisor", "Manager", "Coordinator", "IT staff", "Comptroller" };
            var map = order.ToDictionary(r => r, r => new AssetEmailRoleCoverage { Role = r });
            foreach (var p in everyone)
            {
                foreach (var raw in (p.Roles ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    string role = raw.Replace(" approver", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
                    if (!map.TryGetValue(role, out var row)) { row = new AssetEmailRoleCoverage { Role = role }; map[role] = row; }
                    row.Total++;
                    if (p.Source == "Own") row.OwnAddress++;
                    else if (p.Source == "Branch") row.BranchAddress++;
                    else row.NoAddress++;
                }
            }
            return map.Values.Where(r => r.Total > 0).ToList();
        }

        private static List<AssetEmailReadinessItem> BuildChecklist(AssetEmailOverviewViewModel vm)
        {
            var list = new List<AssetEmailReadinessItem>();

            list.Add(vm.SmtpConfigured
                ? new AssetEmailReadinessItem { Title = "Mail server", State = "ok", Detail = $"{vm.Smtp.Host}:{vm.Smtp.Port}, sending as {vm.Smtp.From}. Set in: {vm.Smtp.Source.ToLowerInvariant()}." }
                : new AssetEmailReadinessItem { Title = "Mail server", State = "bad", Detail = "No mail server or sender address is set, so nothing can be sent.", ActionText = vm.IsDeveloper ? "Open the SMTP settings" : null, ActionController = "AssetEmailAdmin", ActionAction = "Smtp" });

            list.Add(vm.Ready
                ? new AssetEmailReadinessItem { Title = "Database tables", State = "ok", Detail = "The switch and the email log are stored in the database." }
                : new AssetEmailReadinessItem { Title = "Database tables", State = "bad", Detail = "Ask the database administrator to run Migration_AssetEmail_CreateTables.sql. Until then the switch follows the configuration setting and nothing is logged." });

            list.Add(string.IsNullOrWhiteSpace(vm.BaseUrl)
                ? new AssetEmailReadinessItem { Title = "Link in the emails", State = "warn", Detail = "BaseUrl is not set, so emails have no Open request button." }
                : new AssetEmailReadinessItem { Title = "Link in the emails", State = "ok", Detail = $"The Open request button points to {vm.BaseUrl}." });

            if (vm.LastTest == null)
                list.Add(new AssetEmailReadinessItem { Title = "Test email", State = "warn", Detail = "No test email has been sent yet. Send one before switching email on.", ActionText = "Send a test", ActionController = "AssetEmailAdmin", ActionAction = "Preview" });
            else if (vm.LastTest.Status == "Sent")
                list.Add(new AssetEmailReadinessItem { Title = "Test email", State = "ok", Detail = $"The last test was delivered to the mail server on {vm.LastTest.CreatedAt.ToLocalTime():MMM d, h:mm tt}." });
            else
                list.Add(new AssetEmailReadinessItem { Title = "Test email", State = "bad", Detail = "The last test failed: " + (vm.LastTest.Detail ?? "no reason recorded"), ActionText = "Send another test", ActionController = "AssetEmailAdmin", ActionAction = "Preview" });

            string state = vm.ReachablePercent >= 80 ? "ok" : vm.ReachablePercent >= 50 ? "warn" : "bad";
            list.Add(new AssetEmailReadinessItem
            {
                Title = "People who can be emailed",
                State = state,
                Detail = $"{vm.OwnAddress + vm.BranchAddress} of {vm.TotalPeople} approvers have an address ({vm.NoAddress} get the bell notification only).",
                ActionText = vm.NoAddress > 0 ? "See who is missing" : null,
                ActionController = "AssetEmailAdmin",
                ActionAction = "Index"
            });
            return list;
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
            if (enabled && !await _email.IsSmtpConfiguredAsync())
            {
                TempData["ErrorMessage"] = "Email cannot be switched on yet: no mail server and sender address are set.";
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
                vm.Totals = await _repo.GetSummaryAsync(36500);
            }
            return View(vm);
        }

        // ── Preview and test ─────────────────────────────────────────────────

        private static readonly Dictionary<string, (string Audience, string Trigger)> Descriptions = new()
        {
            [AssetNotificationType.PendingSupervisor]  = ("The department Supervisors", "A request is submitted"),
            [AssetNotificationType.PendingManager]     = ("The department Manager", "The department Supervisor signs"),
            [AssetNotificationType.PendingIT]          = ("IT Supervisors", "The Manager signs"),
            [AssetNotificationType.PendingITManager]   = ("IT Managers", "IT signs the request"),
            [AssetNotificationType.PendingITSecretary] = ("The IT Secretary", "The Manager signs"),
            [AssetNotificationType.PendingMaterials]   = ("Materials Section approvers", "The Comptroller signs"),
            [AssetNotificationType.PendingComptroller] = ("The Comptroller", "The IT Manager signs"),
            [AssetNotificationType.FulfillReady]       = ("IT staff", "The Comptroller gives final approval"),
            [AssetNotificationType.Rejected]           = ("The requester", "Any approver rejects the request")
        };

        [HttpGet]
        public async Task<IActionResult> Preview(string? kind)
        {
            var denied = Guard(out var user);
            if (denied != null) return denied;

            var smtp = await _smtp.GetAsync();
            var vm = new AssetEmailPreviewViewModel
            {
                Ready = await _repo.IsReadyAsync(),
                SmtpConfigured = smtp.IsConfigured,
                IsDeveloper = user!.IsDeveloper,
                SmtpSummary = smtp.IsConfigured ? $"{smtp.Host}:{smtp.Port}, sending as {smtp.From}" : string.Empty
            };
            int step = 0;
            foreach (var (type, label) in AssetEmailWording.Kinds)
            {
                var sample = _email.BuildSample(type);
                if (sample == null) continue;
                Descriptions.TryGetValue(type, out var d);
                vm.Items.Add(new AssetEmailPreviewItem { Step = ++step, Kind = type, Label = label, Audience = d.Audience ?? string.Empty, Trigger = d.Trigger ?? string.Empty, Subject = sample.Value.Subject });
            }
            vm.SelectedKind = vm.Items.Any(i => i.Kind == kind) ? kind! : (vm.Items.FirstOrDefault()?.Kind ?? string.Empty);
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
            if (error == null) TempData["SuccessMessage"] = $"A test email was sent to {address?.Trim()}. Check that inbox, and the Email log.";
            else TempData["ErrorMessage"] = error;
            return RedirectToAction(nameof(Preview), new { kind });
        }

        // ── SMTP settings (developer accounts only) ──────────────────────────

        [HttpGet]
        public async Task<IActionResult> Smtp()
        {
            var denied = GuardDeveloper(out _);
            if (denied != null) return denied;
            return View(await BuildSmtpViewModelAsync(null, null));
        }

        private async Task<AssetEmailSmtpViewModel> BuildSmtpViewModelAsync(AssetEmailSmtpForm? submitted, List<string>? errors)
        {
            var effective = await _smtp.GetAsync();
            var config = _smtp.GetFromConfiguration();
            var saved = await _repo.GetSmtpAsync();
            var vm = new AssetEmailSmtpViewModel
            {
                TableReady = await _repo.IsSmtpTableReadyAsync(),
                PauseTableReady = await _repo.IsMailPauseTableReadyAsync(),
                MailPaused = await _repo.IsMailPausedAsync(),
                Saved = saved,
                Effective = effective,
                Config = config,
                IsHttps = Request.IsHttps,
                EmailEnabled = (await _repo.GetEnabledSettingAsync()) ?? _configuration.GetValue<bool>("AssetEmail:Enabled"),
                Errors = errors ?? new List<string>()
            };
            // The form starts from what is in use now, so a developer edits the real values.
            vm.Form = submitted ?? new AssetEmailSmtpForm
            {
                Host = effective.Host,
                Port = effective.Port > 0 ? effective.Port : 25,
                EnableSsl = effective.EnableSsl,
                FromAddress = effective.From,
                FromName = effective.FromName,
                TimeoutSeconds = effective.TimeoutSeconds
            };
            return vm;
        }

        /// <summary>Checks the typed values. Returns the problems, in plain words, or an empty list.</summary>
        private static List<string> ValidateSmtp(AssetEmailSmtpForm f)
        {
            var errors = new List<string>();
            f.Host = (f.Host ?? string.Empty).Trim();
            f.FromAddress = (f.FromAddress ?? string.Empty).Trim();
            f.FromName = (f.FromName ?? string.Empty).Trim();

            if (f.Host.Length == 0) errors.Add("Enter the mail server's name or IP address.");
            else if (!HostPattern.IsMatch(f.Host)) errors.Add("The mail server must be a name or an IP address: letters, digits, dots and hyphens only, with no spaces or slashes.");

            if (f.Port < 1 || f.Port > 65535) errors.Add("The port must be a number from 1 to 65535. Mail servers usually use 25, 587 or 465.");

            if (f.FromAddress.Length == 0) errors.Add("Enter the address the emails are sent from.");
            else if (f.FromAddress.Length > 255 || !MailAddress.TryCreate(f.FromAddress, out var parsed) || parsed.Address != f.FromAddress)
                errors.Add("The sender address is not a valid email address. Enter one address, such as itd.support@yakult.ph.");

            if (f.FromName.Length > 100) errors.Add("The sender name can be at most 100 characters.");
            else if (f.FromName.Any(char.IsControl)) errors.Add("The sender name cannot contain line breaks or control characters.");

            if (f.TimeoutSeconds < SmtpSettingsProvider.MinTimeoutSeconds || f.TimeoutSeconds > SmtpSettingsProvider.MaxTimeoutSeconds)
                errors.Add($"The wait time must be from {SmtpSettingsProvider.MinTimeoutSeconds} to {SmtpSettingsProvider.MaxTimeoutSeconds} seconds.");
            return errors;
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SaveSmtp(AssetEmailSmtpForm form)
        {
            var denied = GuardDeveloper(out var user);
            if (denied != null) return denied;

            if (!await _repo.IsSmtpTableReadyAsync())
            {
                TempData["ErrorMessage"] = "Run Migration_AssetEmailSmtp_CreateTable.sql first. The settings are stored in the database.";
                return RedirectToAction(nameof(Smtp));
            }
            var errors = ValidateSmtp(form);
            if (errors.Count > 0) return View("Smtp", await BuildSmtpViewModelAsync(form, errors));

            await _repo.SaveSmtpAsync(new AssetEmailSmtpRow
            {
                Host = form.Host,
                Port = form.Port,
                EnableSsl = form.EnableSsl,
                FromAddress = form.FromAddress,
                FromName = string.IsNullOrWhiteSpace(form.FromName) ? null : form.FromName,
                TimeoutSeconds = form.TimeoutSeconds
            }, user!.UserId);
            TempData["SuccessMessage"] = $"Saved. Emails now go through {form.Host}:{form.Port} as {form.FromAddress}. Send a test to check it.";
            return RedirectToAction(nameof(Smtp));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ResetSmtp()
        {
            var denied = GuardDeveloper(out _);
            if (denied != null) return denied;

            await _repo.ClearSmtpAsync();
            TempData["SuccessMessage"] = "The saved settings were removed. The portal uses the settings in its configuration file again.";
            return RedirectToAction(nameof(Smtp));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> SetMailPaused(bool paused)
        {
            var denied = GuardDeveloper(out var user);
            if (denied != null) return denied;

            if (!await _repo.IsMailPauseTableReadyAsync())
            {
                TempData["ErrorMessage"] = "Run Migration_MailSendingPause_CreateTable.sql first. The pause switch is stored in the database.";
                return RedirectToAction(nameof(Smtp));
            }

            await _repo.SetMailPausedAsync(paused, user!.UserId);
            TempData["SuccessMessage"] = paused
                ? "Mail sending is PAUSED. The Request Portal sends no email (asset emails and cartridge notifications) until you resume it."
                : "Mail sending is ON again. The Request Portal sends email as before.";
            return RedirectToAction(nameof(Smtp));
        }

        /// <summary>Connects to the typed mail server and reports what it offers. No login, no mail.</summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> CheckSmtp(string host, int port)
        {
            var denied = GuardDeveloper(out _);
            if (denied != null) return StatusCode(StatusCodes.Status403Forbidden, new { reachable = false, error = "Developer accounts only." });

            host = (host ?? string.Empty).Trim();
            if (!HostPattern.IsMatch(host))
                return Json(new { reachable = false, error = "The mail server must be a name or an IP address: letters, digits, dots and hyphens only." });

            var result = await _checker.CheckAsync(host, port);
            return Json(new
            {
                reachable = result.Reachable,
                banner = result.Banner,
                capabilities = result.Capabilities,
                offersStartTls = result.OffersStartTls,
                offersLogin = result.OffersLogin,
                milliseconds = result.Milliseconds,
                error = result.Error
            });
        }
    }
}
