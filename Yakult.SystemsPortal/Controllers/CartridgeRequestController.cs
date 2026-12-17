using Microsoft.AspNetCore.Mvc;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Models.ViewModels;
using Yakult.SystemsPortal.Services;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;
using Yakult.SystemsPortal.Extensions;
using Yakult.SystemsPortal.Repositories;
using System.Linq;

namespace Yakult.SystemsPortal.Controllers
{
    // IMPORTANT:
    // Users select cartridges by MODEL and QUANTITY for usability.
    // Internally, the system always resolves requests to specific
    // cartridges using ItemId / SerialNumber.
    // Model-based auto-matching is forbidden and must never be reintroduced.

    /// <summary>
    /// Controller for Request Portal functionality.
    /// Users select by Model + Quantity (they don't know serial numbers).
    /// System resolves to specific ItemIds at submission time.
    /// </summary>
    [Authorize]
    public class CartridgeRequestController : Controller
    {
        private readonly IRequesterPortalService _portalService;
        private readonly ILogger<CartridgeRequestController> _logger;
        private readonly IActivityLogRepository _activityLog;
        private readonly ICartridgeAuthorizationWebRepository _authRepo;
        private readonly IRequesterResolver _requesters;
        private readonly ICartridgeRequestEmailService _cartMail;
        private readonly IWebHostEnvironment _environment;

        public CartridgeRequestController(IRequesterPortalService portalService,
                                 ILogger<CartridgeRequestController> logger,
                                 IActivityLogRepository activityLog,
                                 ICartridgeAuthorizationWebRepository authRepo,
                                 IRequesterResolver requesters,
                                 ICartridgeRequestEmailService cartMail,
                                 IWebHostEnvironment environment)
        {
            _portalService = portalService;
            _logger        = logger;
            _activityLog   = activityLog;
            _authRepo      = authRepo;
            _requesters    = requesters;
            _cartMail      = cartMail;
            _environment   = environment;
        }

        private static readonly HashSet<string> ApproverPositions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "ACCOUNT COORDINATOR",
                "ACTING ACCOUNT COORDINATOR",
                "ASST. COORDINATOR",
                "LADY COORDINATOR",
                "ACTING JR. ASST. MANAGER",
                "ASST. MANAGER",
                "JR. ASST. MANAGER",
                "SUPERVISOR",
                "MANAGER",
                "COORDINATOR"
            };

        private static readonly string[] ConsumableCategories = { "Ink", "Printerhead", "Toner" };

        /// <summary>
        /// Loads the Ink/Printhead/Toner Cartridge model dropdowns, keyed by category,
        /// for the category selector alongside the existing Cartridge dropdown.
        /// </summary>
        private Dictionary<string, List<CartridgeModelAvailabilityViewModel>> LoadConsumableModelsByCategory()
        {
            var result = new Dictionary<string, List<CartridgeModelAvailabilityViewModel>>();
            foreach (var category in ConsumableCategories)
                result[category] = _portalService.GetConsumableModelsWithAvailability(category);
            return result;
        }

        /// <summary>
        /// Gets the current logged-in user from session.
        /// </summary>
        // CartridgeRequestController runs in the Systems Portal, which signs users in with
        // cookie claims instead of the Request Portal's session object. This builds the same
        // UserSessionModel the copied logic expects from those claims; names that only exist
        // on the employee record are filled in by ResolveCurrentUserAsync.
        private UserSessionModel? GetCurrentUser()
        {
            if (HttpContext.Items["CartridgeRequestUser"] is UserSessionModel cached) return cached;
            if (User.Identity?.IsAuthenticated != true) return null;

            int? ClaimInt(string type) =>
                int.TryParse(User.FindFirstValue(type), out var value) ? value : null;

            var user = new UserSessionModel
            {
                UserId             = ClaimInt(ClaimTypes.NameIdentifier) ?? 0,
                UserName           = User.FindFirstValue(ClaimTypes.Name) ?? User.Identity!.Name ?? string.Empty,
                Email              = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
                IsDeveloper        = User.HasClaim("IsDeveloper", "true"),
                EmployeeId         = ClaimInt("EmployeeId"),
                EmployeeName       = User.FindFirstValue(ClaimTypes.Name),
                EmployeePosition   = User.FindFirstValue("EmployeePosition"),
                CompanyId          = ClaimInt("CompanyId"),
                BranchId           = ClaimInt("BranchId"),
                DepartmentId       = ClaimInt("DepartmentId"),
                Roles              = User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(),
                IsDepartmentAccountSession      = User.HasClaim("IsDepartmentAccount", "true"),
                DepartmentAccountCompanyId      = ClaimInt("DeptAccountCompanyId"),
                DepartmentAccountDepartmentId   = ClaimInt("DeptAccountDepartmentId"),
                DepartmentAccountBranchId       = ClaimInt("DeptAccountBranchId")
            };
            HttpContext.Items["CartridgeRequestUser"] = user;
            return user;
        }

        /// <summary>
        /// The independent network-account (AD) requester, like the asset forms: signed in with a
        /// domain account that has no portal/employee link. Null for linked employees and dept accounts.
        /// </summary>
        private async Task<AssetRequester?> ResolveAdRequesterAsync()
        {
            if (HttpContext.Items["CartridgeAdRequester"] is AssetRequester cached) return cached;
            var user = GetCurrentUser();
            if (user == null || user.IsDepartmentAccountSession || (user.EmployeeId.HasValue && user.EmployeeId.Value > 0)) return null;
            var requester = await _requesters.ResolveAsync(User);
            if (requester is { IsAdAccount: true })
            {
                HttpContext.Items["CartridgeAdRequester"] = requester;
                return requester;
            }
            return null;
        }

        /// <summary>Fills employee/organization names from the employee record (claims carry ids only), once per request.</summary>
        private async Task<UserSessionModel?> ResolveCurrentUserAsync(UserSessionModel? user)
        {
            if (user == null || user.EmployeeId is null or <= 0) return user;
            var requester = await _requesters.ResolveAsync(User);
            if (requester == null) return user;
            if (!string.IsNullOrWhiteSpace(requester.Name)) user.EmployeeName = requester.Name;
            if (!string.IsNullOrWhiteSpace(requester.Position)) user.EmployeePosition = requester.Position;
            if (!string.IsNullOrWhiteSpace(requester.CompanyName)) user.CompanyName = requester.CompanyName;
            if (!string.IsNullOrWhiteSpace(requester.BranchName)) user.BranchName = requester.BranchName;
            if (!string.IsNullOrWhiteSpace(requester.DepartmentName)) user.DepartmentName = requester.DepartmentName;
            return user;
        }

        private static string AggregateGroupStatus(List<string> statuses)
        {
            if (statuses.Count == 0) return string.Empty;
            var upper = statuses.Select(s => s?.ToUpperInvariant() ?? "").ToList();
            bool anyUnfulfilled   = upper.Any(s => s == "UNFULFILLED" || s.Contains("PARTIALLY"));
            bool anyFulfilled     = upper.Any(s => s == "FULFILLED" || s == "COMPLETED" || s == "REPLACED");
            bool anyActive        = upper.Any(s => s == "UNDER REVIEW" || s == "PROCESSING");
            if (anyUnfulfilled && (anyFulfilled || anyActive)) return "Partially Fulfilled";
            if (anyUnfulfilled) return "Unfulfilled";
            if (anyFulfilled)   return "Fulfilled";
            return statuses[0];
        }

        private List<EmployeeViewModel> ReloadEmployeesForUser(UserSessionModel? user)
        {
            return _portalService.GetActiveEmployees();
        }

        private void SetCommonViewBag(UserSessionModel? user)
        {
            ViewBag.CurrentUserName = user?.UserName;
            ViewBag.IsLoggedIn      = user?.IsLoggedIn ?? false;
            ViewBag.IsApprover      = user != null
                && !string.IsNullOrWhiteSpace(user.EmployeePosition)
                && ApproverPositions.Contains(user.EmployeePosition.Trim());
            ViewBag.IsDeveloper     = user?.IsDeveloper ?? false;
            ViewBag.IsITStaff       = user?.IsITStaff ?? false;
            ViewBag.IsITDepartment  = user?.IsITDepartment ?? false;
        }

        /// <summary>
        /// Displays the New Request form with Model + Quantity selection.
        /// Redirects to Authorization/EmployeeStatus if the employee has no valid authorization.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            var currentUser = await ResolveCurrentUserAsync(GetCurrentUser());

            // No pre-authorization gate — employees submit freely.
            // The request is created as 'Awaiting Authorization' and becomes visible
            // on the WinForms fulfillment page only after the supervisor signs.

            bool isDeptAccount = currentUser?.IsDepartmentAccountSession == true;

            List<EmployeeViewModel> deptAccountEmployees = new();
            if (isDeptAccount)
            {
                // Load employees scoped to the dept account's company+dept+branch
                int comId  = currentUser!.DepartmentAccountCompanyId    ?? 0;
                int deptId = currentUser!.DepartmentAccountDepartmentId ?? 0;
                int brId   = currentUser!.DepartmentAccountBranchId     ?? 0;
                if (comId > 0 && deptId > 0 && brId > 0)
                    deptAccountEmployees = _portalService.GetEmployeesByAccount(comId, deptId, brId);
            }

            var model = new NewRequestPageViewModel
            {
                Request = new CartridgeRequestViewModel
                {
                    // For normal employees: auto-fill from session
                    // For dept accounts: left blank — user picks from employee picker
                    EmployeeName     = isDeptAccount ? string.Empty : (currentUser?.EmployeeName ?? currentUser?.UserName ?? string.Empty),
                    EmployeePosition = isDeptAccount ? string.Empty : (currentUser?.EmployeePosition ?? string.Empty),
                    DestinationCompanyId    = isDeptAccount ? 0 : (currentUser?.CompanyId    ?? 0),
                    DestinationBranchId     = isDeptAccount ? 0 : (currentUser?.BranchId     ?? 0),
                    DestinationDepartmentId = isDeptAccount ? 0 : (currentUser?.DepartmentId ?? 0)
                },
                RequestItems = new List<CartridgeRequestItemViewModel> { new CartridgeRequestItemViewModel() },
                CartridgeModels        = _portalService.GetCartridgeModelsWithAvailability(),
                ConsumableModelsByCategory = LoadConsumableModelsByCategory(),
                Companies              = _portalService.GetActiveCompanies(),
                Branches               = _portalService.GetAllBranches(),
                Departments            = _portalService.GetAllDepartments(),
                Employees              = _portalService.GetActiveEmployees(),
                DeptAccountEmployees   = deptAccountEmployees
            };

            // Independent network account: name from AD, organization chosen on the form
            // (preselected when the AD email matched exactly one employee).
            var adRequester = await ResolveAdRequesterAsync();
            ViewBag.IsAdRequester = adRequester != null;
            if (adRequester != null)
            {
                model.Request.EmployeeName          = adRequester.Name;
                model.Request.EmployeePosition      = string.Empty;
                model.Request.DestinationCompanyId    = adRequester.CompanyId    ?? 0;
                model.Request.DestinationBranchId     = adRequester.BranchId     ?? 0;
                model.Request.DestinationDepartmentId = adRequester.DepartmentId ?? 0;
            }

            SetCommonViewBag(currentUser);
            ViewBag.IsDeptAccount  = isDeptAccount;
            ViewBag.CompanyName    = isDeptAccount ? (currentUser?.DepartmentAccountCompanyName    ?? "N/A") : (currentUser?.CompanyName    ?? "N/A");
            ViewBag.BranchName     = isDeptAccount ? (currentUser?.DepartmentAccountBranchName     ?? "N/A") : (currentUser?.BranchName     ?? "N/A");
            ViewBag.DepartmentName = isDeptAccount ? (currentUser?.DepartmentAccountDepartmentName ?? "N/A") : (currentUser?.DepartmentName ?? "N/A");

            return View(model);
        }

        /// <summary>
        /// Submits a new cartridge request using Model + Quantity selection.
        /// System resolves Model → ItemIds at submission time (FIFO order).
        /// </summary>
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(NewRequestPageViewModel model)
        {
            // Strip completely blank rows (e.g. user accidentally clicked "Add another model").
            // After stripping, clear all RequestItems ModelState keys — indices shift and stale
            // errors from the removed rows would otherwise keep ModelState invalid.
            if (model.RequestItems != null)
            {
                model.RequestItems = model.RequestItems
                    .Where(x => x != null && !string.IsNullOrWhiteSpace(x.CartridgeModel))
                    .ToList();

                var staleItemKeys = ModelState.Keys
                    .Where(k => k.StartsWith("RequestItems["))
                    .ToList();
                foreach (var k in staleItemKeys)
                    ModelState.Remove(k);
            }

            bool hasRequestItems = model.RequestItems != null
                && model.RequestItems.Any(x => x != null && !string.IsNullOrWhiteSpace(x.CartridgeModel));

            if (hasRequestItems)
            {
                ModelState.Remove("Request.TypedModelNumber");
            }

            // For dept accounts, employee data is resolved server-side from SelectedEmployeeId
            // so the hidden form fields may be empty. Remove their validation errors.
            var currentUserCheck = await ResolveCurrentUserAsync(GetCurrentUser());
            if (currentUserCheck?.IsDepartmentAccountSession == true)
            {
                ModelState.Remove("Request.EmployeeName");
                ModelState.Remove("Request.EmployeePosition");
                ModelState.Remove("Request.DestinationCompanyId");
                ModelState.Remove("Request.DestinationBranchId");
                ModelState.Remove("Request.DestinationDepartmentId");
            }

            // Independent network account: name comes from AD and the employee position is not
            // known, so only the position validation is dropped (org ids stay required below).
            var adRequesterCheck = await ResolveAdRequesterAsync();
            if (adRequesterCheck != null)
            {
                ModelState.Remove("Request.EmployeePosition");
            }

            // ReceivedById is only required for PICKUP; skip validation for DELIVERY.
            // CartridgeRequestViewModel.ReceivedById has no [Required] attribute (it's an int?
            // with no server-side annotation), so without this explicit check a PICKUP request
            // whose "Received By" combo was typed into but never actually clicked/committed
            // (the hidden field stays empty) silently saves with ReceivedById = NULL instead of
            // failing validation — exactly what let ReqId 1488 through with no receiver recorded.
            if (model.Request?.DistributionMethod == "DELIVERY")
            {
                ModelState.Remove("Request.ReceivedById");
            }
            else if (model.Request?.DistributionMethod == "PICKUP" &&
                     (!model.Request.ReceivedById.HasValue || model.Request.ReceivedById.Value <= 0))
            {
                ModelState.AddModelError("Request.ReceivedById", "Please select who will receive the cartridges (Received By).");
            }

            if (!ModelState.IsValid)
            {
                if (model.RequestItems == null || model.RequestItems.Count == 0)
                {
                    model.RequestItems = new List<CartridgeRequestItemViewModel>
                    {
                        new CartridgeRequestItemViewModel()
                    };
                }

                // Reload dropdown data
                model.CartridgeModels = _portalService.GetCartridgeModelsWithAvailability();
                model.ConsumableModelsByCategory = LoadConsumableModelsByCategory();
                model.Companies = _portalService.GetActiveCompanies();
                model.Branches = _portalService.GetAllBranches();
                model.Departments = _portalService.GetAllDepartments();
                var currentUserForReload = GetCurrentUser();
                bool isDeptAccReload = currentUserForReload?.IsDepartmentAccountSession == true;
                if (isDeptAccReload)
                {
                    int comId  = currentUserForReload!.DepartmentAccountCompanyId    ?? 0;
                    int deptId = currentUserForReload!.DepartmentAccountDepartmentId ?? 0;
                    int brId   = currentUserForReload!.DepartmentAccountBranchId     ?? 0;
                    var scopedEmps = (comId > 0 && deptId > 0 && brId > 0)
                        ? _portalService.GetEmployeesByAccount(comId, deptId, brId)
                        : new List<EmployeeViewModel>();
                    model.Employees            = scopedEmps;
                    model.DeptAccountEmployees = scopedEmps;
                }
                else
                {
                    model.Employees = _portalService.GetActiveEmployees();
                }
                SetCommonViewBag(currentUserForReload);
                ViewBag.IsDeptAccount  = isDeptAccReload;
                ViewBag.IsAdRequester  = adRequesterCheck != null;
                ViewBag.CompanyName    = isDeptAccReload ? (currentUserForReload?.DepartmentAccountCompanyName    ?? "N/A") : (currentUserForReload?.CompanyName    ?? "N/A");
                ViewBag.BranchName     = isDeptAccReload ? (currentUserForReload?.DepartmentAccountBranchName     ?? "N/A") : (currentUserForReload?.BranchName     ?? "N/A");
                ViewBag.DepartmentName = isDeptAccReload ? (currentUserForReload?.DepartmentAccountDepartmentName ?? "N/A") : (currentUserForReload?.DepartmentName ?? "N/A");
                return View("Index", model);
            }

            try
            {
                var currentUser = GetCurrentUser();

                // Dept account path: resolve selected employee
                EmployeeViewModel? deptAccountEmployee = null;
                var adRequester = await ResolveAdRequesterAsync();
                if (currentUser?.IsDepartmentAccountSession == true)
                {
                    if (!model.SelectedEmployeeId.HasValue || model.SelectedEmployeeId.Value <= 0)
                    {
                        TempData["ErrorMessage"] = "Please select an employee to submit the request on behalf of.";
                        return RedirectToAction("Index");
                    }

                    var employees = _portalService.GetActiveEmployees();
                    deptAccountEmployee = employees.FirstOrDefault(e => e.EmpId == model.SelectedEmployeeId.Value);
                    if (deptAccountEmployee == null)
                    {
                        TempData["ErrorMessage"] = "Selected employee not found. Please try again.";
                        return RedirectToAction("Index");
                    }
                }
                else if (adRequester == null && (currentUser == null || !currentUser.EmployeeId.HasValue || currentUser.EmployeeId.Value <= 0))
                {
                    // HARD REQUIREMENT for non-dept-account: Employee ID must exist in session
                    TempData["ErrorMessage"] = "Your account is not linked to an employee. Please contact an administrator to complete your account setup.";
                    return RedirectToAction("Index");
                }

                if (adRequester != null)
                {
                    // Network-account path (like the asset forms): the organization picked on the
                    // form is required, and the AD identity columns/nulled creator from
                    // Migration_Request_AddAdRequester.sql must be in place before storing.
                    if (model.Request.DestinationCompanyId <= 0 || model.Request.DestinationBranchId <= 0 || model.Request.DestinationDepartmentId <= 0)
                    {
                        TempData["ErrorMessage"] = "Please select your company, branch and department.";
                        return RedirectToAction("Index");
                    }
                    if (!await _portalService.AdRequestReadyAsync())
                    {
                        TempData["ErrorMessage"] = "Network-account cartridge requests are not enabled yet. Please contact IT Support.";
                        return RedirectToAction("Index");
                    }
                }

                // Set audit fields from session
                model.Request.CreatedByUserId = currentUser!.UserId;
                model.Request.DateRequested = DateTime.Now;

                // CRITICAL: Override destination and requester fields
                // For dept accounts: use selected employee's data as source of truth
                // For normal employees: use session employee data
                if (deptAccountEmployee != null)
                {
                    model.Request.EmployeeName           = deptAccountEmployee.Name;
                    model.Request.EmployeePosition       = deptAccountEmployee.Position;
                    model.Request.DestinationCompanyId   = deptAccountEmployee.ComId;
                    model.Request.DestinationBranchId    = deptAccountEmployee.BranchId;
                    model.Request.DestinationDepartmentId = deptAccountEmployee.DeptId;
                    model.Request.DestinationCompanyName  = deptAccountEmployee.CompanyName;
                    model.Request.DestinationBranchName   = deptAccountEmployee.BranchName;
                    model.Request.DestinationDepartmentName = deptAccountEmployee.DepartmentName;
                }
                else if (adRequester != null)
                {
                    // Network account: name from AD (never the posted field), organization from the form.
                    model.Request.EmployeeName           = adRequester.Name;
                    model.Request.EmployeePosition       = string.Empty;
                    model.Request.DestinationCompanyName  = _portalService.GetActiveCompanies().FirstOrDefault(c => c.ComId == model.Request.DestinationCompanyId)?.Name;
                    model.Request.DestinationBranchName   = _portalService.GetAllBranches().FirstOrDefault(b => b.BranchId == model.Request.DestinationBranchId)?.Name;
                    model.Request.DestinationDepartmentName = _portalService.GetAllDepartments().FirstOrDefault(d => d.DeptId == model.Request.DestinationDepartmentId)?.Name;
                }
                else
                {
                    model.Request.DestinationCompanyId      = currentUser.CompanyId    ?? 0;
                    model.Request.DestinationBranchId       = currentUser.BranchId     ?? 0;
                    model.Request.DestinationDepartmentId   = currentUser.DepartmentId ?? 0;
                    model.Request.DestinationCompanyName    = currentUser.CompanyName;
                    model.Request.DestinationBranchName     = currentUser.BranchName;
                    model.Request.DestinationDepartmentName = currentUser.DepartmentName;
                }

                // Resolve ReceivedByName for snapshot display (lookup from employee list)
                if (model.Request.DistributionMethod == "PICKUP" && model.Request.ReceivedById.HasValue)
                {
                    var employees = ReloadEmployeesForUser(currentUser);
                    var receiver = employees.FirstOrDefault(e => e.EmpId == model.Request.ReceivedById.Value);
                    model.Request.ReceivedByName = receiver?.Name;
                }

                // Determine the employee ID and department ID to use for the request
                int submittingEmpId  = deptAccountEmployee != null ? deptAccountEmployee.EmpId  : (adRequester != null ? 0 : currentUser!.EmployeeId!.Value);
                int submittingDeptId = deptAccountEmployee != null ? deptAccountEmployee.DeptId  : (adRequester != null ? model.Request.DestinationDepartmentId : (currentUser!.DepartmentId ?? 0));

                // Submit request — created as 'Awaiting Authorization' (not yet visible on fulfillment).
                // Network accounts go through the dept-level assisted core (EmpId NULL, org on the row).
                Guid submissionSessionId;
                List<int> requestIds;
                if (adRequester != null)
                {
                    requestIds = _portalService.CreateAssistedCartridgeRequestByModel(
                        model.Request,
                        model.RequestItems ?? new List<CartridgeRequestItemViewModel>(),
                        null,
                        adRequester.AdAccount,
                        adRequester.Email,
                        adRequester.Name,
                        out submissionSessionId);
                }
                else
                {
                    requestIds = _portalService.CreateCartridgeRequestByModel(
                        model.Request,
                        model.RequestItems ?? new List<CartridgeRequestItemViewModel>(),
                        submittingEmpId,
                        out submissionSessionId);
                }

                // Create authorization linked to this submission.
                // IsDeveloper / LevelRank >= 999 accounts are auto-approved.
                // All other employees (including higher-up positions) get Pending so they can self-sign.
                bool wasAutoApproved = false;
                int newAuthId = 0;
                if (submittingDeptId > 0)
                {
                    string modelsForAuth = model.RequestItems != null && model.RequestItems.Any()
                        ? System.Text.Json.JsonSerializer.Serialize(
                            model.RequestItems
                                .Where(x => !string.IsNullOrWhiteSpace(x.CartridgeModel))
                                .Select(x => new { model = x.CartridgeModel, qty = x.Quantity, good = x.GoodEmptyQty, damaged = x.DamagedEmptyQty })
                                .ToList())
                        : model.Request.TypedModelNumber ?? model.Request.ModelNumber ?? string.Empty;

                    if (adRequester != null)
                    {
                        // No employee/portal user to auto-approve against: pending auth for the
                        // chosen department's approvers (same record an IT dept-level request gets).
                        newAuthId = await _authRepo.CreateITPendingAsync(0, submittingDeptId, submissionSessionId, modelsForAuth, 0);
                    }
                    else
                    {
                        (wasAutoApproved, newAuthId) = await _authRepo.CreateAutoOrPendingAsync(
                            submittingEmpId,
                            submittingDeptId,
                            submissionSessionId,
                            modelsForAuth,
                            currentUser!.UserId);
                    }
                }

                // Approvers get the same button email as asset requests when the authorization is
                // still pending (auto-approved developer submissions need no one's signature).
                if (!wasAutoApproved && newAuthId > 0)
                {
                    string summary = model.RequestItems != null && model.RequestItems.Any()
                        ? string.Join(", ", model.RequestItems
                            .Where(x => !string.IsNullOrWhiteSpace(x.CartridgeModel))
                            .Select(x => $"{x.CartridgeModel} x{x.Quantity}"))
                        : (model.Request.TypedModelNumber ?? model.Request.ModelNumber ?? string.Empty);
                    string organization = string.Join(" / ", new[]
                    {
                        model.Request.DestinationCompanyName,
                        model.Request.DestinationBranchName,
                        model.Request.DestinationDepartmentName
                    }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    await _cartMail.SendPendingAuthorizationAsync(
                        model.Request.DestinationCompanyId,
                        model.Request.DestinationBranchId,
                        model.Request.DestinationDepartmentId,
                        model.Request.EmployeeName ?? string.Empty,
                        organization,
                        summary,
                        newAuthId,
                        "#" + string.Join(", #", requestIds));
                }

                _logger.LogInformation("User {UserId} submitted {Count} request(s): {RequestIds}",
                    currentUser!.UserId, requestIds.Count, string.Join(", ", requestIds));

                // Log each created request to dbo.UserActivityLog so portal users appear in the audit trail.
                string submitterName = deptAccountEmployee != null
                    ? $"{currentUser.UserName} (on behalf of {deptAccountEmployee.Name})"
                    : adRequester != null
                        ? adRequester.Name
                        : (currentUser.EmployeeName ?? currentUser.UserName);
                foreach (int reqId in requestIds)
                {
                    _activityLog.LogActivity(
                        currentUser.UserId,
                        "Create",
                        "Request",
                        reqId,
                        $"[Portal] Request #{reqId} submitted by {submitterName}");
                }

                // Create submission snapshot to show in My Requests (Google Forms-style confirmation)
                // Captures EXACTLY what the user entered, not queried from unreliable historical data
                var snapshot = new RequestSubmissionSnapshotViewModel
                {
                    CartridgeModel = model.RequestItems != null && model.RequestItems.Count > 0
                        ? model.RequestItems[0].CartridgeModel
                        : (!string.IsNullOrWhiteSpace(model.Request.TypedModelNumber)
                            ? model.Request.TypedModelNumber
                            : model.Request.ModelNumber ?? string.Empty),
                    Quantity = model.RequestItems != null && model.RequestItems.Count > 0
                        ? model.RequestItems.Sum(x => x.Quantity)
                        : model.Request.Quantity,
                    GoodEmptyQty = model.RequestItems != null && model.RequestItems.Count > 0
                        ? model.RequestItems.Sum(x => x.GoodEmptyQty)
                        : model.Request.GoodEmptyQty,
                    DamagedEmptyQty = model.RequestItems != null && model.RequestItems.Count > 0
                        ? model.RequestItems.Sum(x => x.DamagedEmptyQty)
                        : model.Request.DamagedEmptyQty,
                    Items = model.RequestItems != null
                        ? model.RequestItems
                            .Where(x => x != null)
                            .Select(x => new RequestSubmissionItemSnapshotViewModel
                            {
                                CartridgeModel = x.CartridgeModel,
                                Quantity = x.Quantity,
                                GoodEmptyQty = x.GoodEmptyQty,
                                DamagedEmptyQty = x.DamagedEmptyQty
                            })
                            .ToList()
                        : new List<RequestSubmissionItemSnapshotViewModel>(),
                    RequesterName = model.Request.EmployeeName,
                    RequesterPosition = model.Request.EmployeePosition,
                    Company    = model.Request.DestinationCompanyName    ?? "N/A",
                    Branch     = model.Request.DestinationBranchName     ?? "N/A",
                    Department = model.Request.DestinationDepartmentName ?? "N/A",
                    DistributionMethod = model.Request.DistributionMethod,
                    AdditionalRemarks = model.Request.AdditionalRemarks,
                    SubmissionDate = DateTime.Now,
                    RequestIds = requestIds,
                    ReceivedByName = model.Request.ReceivedByName
                };

                // Store snapshot in session for My Requests view (lightweight, session-scoped)
                HttpContext.Session.SetObject("LastSubmissionSnapshot", snapshot);

                // Personal-account higher-ups sign their own request immediately after submission.
                // Dept account submissions for higher-ups still go through supervisor queue.
                bool isSelfSign = deptAccountEmployee == null
                    && !wasAutoApproved
                    && newAuthId > 0
                    && !string.IsNullOrWhiteSpace(currentUser!.EmployeePosition)
                    && ApproverPositions.Contains(currentUser.EmployeePosition.Trim());

                if (isSelfSign)
                {
                    TempData["SuccessMessage"] = "Request submitted successfully! As an approver, please sign it from the authorization queue in the Request Portal.";
                    return RedirectToAction("MyRequests");
                }

                int requestedModels = model.RequestItems?.Count ?? 0;
                string message = requestedModels <= 1
                    ? "Request submitted successfully!"
                    : $"Request submitted successfully! {requestedModels} model(s) requested.";

                TempData["SuccessMessage"] = message + (wasAutoApproved
                    ? " You can view your submission in the 'My Submitted Requests' tab."
                    : " Your request is awaiting supervisor authorization before it will be processed.");

                return RedirectToAction("MyRequests");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error submitting request");
                ModelState.AddModelError("", ex.ToUserMessage(_environment, "Error submitting request"));

                // Reload dropdown data
                model.CartridgeModels = _portalService.GetCartridgeModelsWithAvailability();
                model.ConsumableModelsByCategory = LoadConsumableModelsByCategory();
                model.Companies = _portalService.GetActiveCompanies();
                model.Branches = _portalService.GetAllBranches();
                model.Departments = _portalService.GetAllDepartments();
                var errorUser = GetCurrentUser();
                model.Employees = ReloadEmployeesForUser(errorUser);
                bool isDeptAccError = errorUser?.IsDepartmentAccountSession == true;
                if (isDeptAccError)
                {
                    int comId  = errorUser!.DepartmentAccountCompanyId    ?? 0;
                    int deptId = errorUser!.DepartmentAccountDepartmentId ?? 0;
                    int brId   = errorUser!.DepartmentAccountBranchId     ?? 0;
                    if (comId > 0 && deptId > 0 && brId > 0)
                        model.DeptAccountEmployees = _portalService.GetEmployeesByAccount(comId, deptId, brId);
                }
                SetCommonViewBag(errorUser);
                ViewBag.IsDeptAccount  = isDeptAccError;
                ViewBag.IsAdRequester  = adRequesterCheck != null;
                ViewBag.CompanyName    = isDeptAccError ? (errorUser?.DepartmentAccountCompanyName    ?? "N/A") : (errorUser?.CompanyName    ?? "N/A");
                ViewBag.BranchName     = isDeptAccError ? (errorUser?.DepartmentAccountBranchName     ?? "N/A") : (errorUser?.BranchName     ?? "N/A");
                ViewBag.DepartmentName = isDeptAccError ? (errorUser?.DepartmentAccountDepartmentName ?? "N/A") : (errorUser?.DepartmentName ?? "N/A");
                return View("Index", model);
            }
        }

        [HttpGet]
        public async Task<IActionResult> MyRequests(string? search, string? status) =>
            await RequestHistoryPage(search, status, deptLevelView: false);

        /// <summary>
        /// "My Department History": every portal request for the user's department (all its
        /// employees' requests and the Dept. Level ones), plus the user's own submissions, for
        /// employee and department accounts alike. Same view as MyRequests.
        /// MATCHES: Yakult.Inventory.App Request Portal "My Department History" tab.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> DeptRequests(string? search, string? status) =>
            await RequestHistoryPage(search, status, deptLevelView: true);

        private async Task<IActionResult> RequestHistoryPage(string? search, string? status, bool deptLevelView)
        {
            try
            {
                var currentUser = GetCurrentUser();
                var adRequester = await ResolveAdRequesterAsync();
                var model = BuildMyRequestsPageModel(currentUser, adRequester, search, status, deptLevelView);
                SetCommonViewBag(currentUser);
                return View("MyRequests", model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading request history");
                TempData["ErrorMessage"] = ex.ToUserMessage(_environment, "Error loading request history");
                return View("MyRequests", new MyRequestsPageViewModel { IsDeptLevelView = deptLevelView });
            }
        }

        /// <summary>
        /// AJAX partner to MyRequests — returns just the _MyRequestsHistoryCard partial (search
        /// box, table, pagination) so the page can swap it in without a full navigation when the
        /// user searches, changes the status filter, clears, or refreshes.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> MyRequestsHistoryPartial(string? search, string? status) =>
            PartialView("_MyRequestsHistoryCard", BuildMyRequestsPageModel(GetCurrentUser(), await ResolveAdRequesterAsync(), search, status, deptLevelView: false));

        /// <summary>AJAX partner to DeptRequests (see MyRequestsHistoryPartial).</summary>
        [HttpGet]
        public async Task<IActionResult> DeptRequestsHistoryPartial(string? search, string? status) =>
            PartialView("_MyRequestsHistoryCard", BuildMyRequestsPageModel(GetCurrentUser(), await ResolveAdRequesterAsync(), search, status, deptLevelView: true));

        private MyRequestsPageViewModel BuildMyRequestsPageModel(UserSessionModel? currentUser, AssetRequester? adRequester, string? search, string? status, bool deptLevelView)
        {
            var fullHistory = currentUser != null ? BuildMyRequestsHistory(currentUser, adRequester, deptLevelView) : new List<RequestHistoryRowViewModel>();

            ViewBag.StatusOptions = fullHistory.Select(h => h.Status).Distinct().OrderBy(s => s).ToList();
            ViewBag.SearchText    = search ?? string.Empty;
            ViewBag.StatusFilter  = status ?? string.Empty;

            return new MyRequestsPageViewModel
            {
                History         = FilterMyRequestsHistory(fullHistory, search, status),
                IsDeptLevelView = deptLevelView
            };
        }

        /// <summary>
        /// Downloads the same rows shown on MyRequests as a CSV — one row per submission
        /// session, matching what's on screen (not the raw per-Request rows underneath),
        /// with the same search/status filter applied so the export matches the current view.
        /// </summary>
        [HttpGet]
        public async Task<IActionResult> ExportMyRequestsCsv(string? search, string? status) =>
            await ExportRequestHistoryCsv(search, status, deptLevelView: false);

        /// <summary>CSV of the My Department History page (see ExportMyRequestsCsv).</summary>
        [HttpGet]
        public async Task<IActionResult> ExportDeptRequestsCsv(string? search, string? status) =>
            await ExportRequestHistoryCsv(search, status, deptLevelView: true);

        private async Task<IActionResult> ExportRequestHistoryCsv(string? search, string? status, bool deptLevelView)
        {
            var currentUser = GetCurrentUser();
            var adRequester = await ResolveAdRequesterAsync();
            var fullHistory = currentUser != null ? BuildMyRequestsHistory(currentUser, adRequester, deptLevelView) : new List<RequestHistoryRowViewModel>();
            var history = FilterMyRequestsHistory(fullHistory, search, status);

            var headers = new[]
            {
                "Set Code", "Date Requested", "Cartridge/Item", "Total Qty", "Returned (Good/Damaged)",
                "Fulfillment Method", "Destination Branch", "Status", "Employee", "Department", "Company", "Remarks"
            };
            var rows = history.Select(h => new object?[]
            {
                h.SetCode, h.DateRequested?.ToString("yyyy-MM-dd HH:mm"), h.CartridgeDisplay, h.TotalQty,
                h.ReturnInfo, h.FulfillmentMethod, h.DestinationBranch, h.Status, h.EmployeeName,
                h.Department, h.Company, h.Remarks
            });

            var csv = CsvExportExtensions.ToCsvBytes(headers, rows);
            string prefix = deptLevelView ? "my-department-history" : "my-requests";
            return File(csv, "text/csv", $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.csv");
        }

        /// <summary>
        /// Builds the grouped (one row per submission session) history shown on MyRequests.
        /// Shared by the page itself and ExportMyRequestsCsv so the CSV always matches what's
        /// on screen.
        /// </summary>
        private List<RequestHistoryRowViewModel> BuildMyRequestsHistory(UserSessionModel currentUser, AssetRequester? adRequester, bool deptLevelView)
        {
            var history = new List<RequestHistoryRowViewModel>();
            // MATCHES: Yakult.Inventory.App RequestHistoryViewModel.LoadAsync.
            // The user's department: the department account's, the employee's own, or (network
            // account) the organization preselected from the AD email match, when there is one.
            bool isDeptAccount = currentUser.IsDepartmentAccountSession;
            int? comId    = isDeptAccount ? currentUser.DepartmentAccountCompanyId    : (currentUser.CompanyId    ?? adRequester?.CompanyId);
            int? branchId = isDeptAccount ? currentUser.DepartmentAccountBranchId     : (currentUser.BranchId     ?? adRequester?.BranchId);
            int? deptId   = isDeptAccount ? currentUser.DepartmentAccountDepartmentId : (currentUser.DepartmentId ?? adRequester?.DepartmentId);

            List<PortalRequestStatusViewModel> raw;
            if (deptLevelView)
                // My Department History page: every portal request for the user's department
                // (every employee's, including the user's own, and the Dept. Level ones,
                // highlighted), plus anything the user submitted themselves.
                raw = _portalService.GetPortalRequestsByUser(currentUser.UserId, comId, branchId, deptId, adAccount: adRequester?.AdAccount);
            else if (isDeptAccount)
                // A Department Account's history: every portal request for its department
                // (Dept. Level ones and its employees'); Dept. Level rows are highlighted.
                raw = _portalService.GetPortalRequestsByUser(currentUser.UserId, comId, branchId, deptId, adAccount: adRequester?.AdAccount);
            else
                // An employee's history: their own submissions only. The department's Dept.
                // Level requests are on the My Department History page. Network accounts match
                // their own submissions by AD account instead of portal user id.
                raw = _portalService.GetPortalRequestsByUser(currentUser.UserId, adAccount: adRequester?.AdAccount);

            // Group by SubmissionSessionId (or ReqId if session not set)
            var grouped = raw
                .GroupBy(x => x.SubmissionSessionId.HasValue
                    ? x.SubmissionSessionId.Value.ToString()
                    : x.ReqId.ToString())
                .OrderByDescending(g => g.Max(x => x.DateCreated));

            foreach (var g in grouped)
            {
                var items = g.ToList();
                var first = items[0];

                string cartridgeDisplay = items.Count == 1
                    ? (first.CartridgeName ?? first.ItemName ?? "—")
                    : string.Join(", ", items
                        .Select(x => x.CartridgeName ?? x.ItemName ?? "—")
                        .Distinct());

                int totalGood    = items.Sum(x => x.GoodEmptyQty);
                int totalDamaged = items.Sum(x => x.DamagedEmptyQty);
                string returnInfo = (totalGood > 0 || totalDamaged > 0)
                    ? $"G:{totalGood} D:{totalDamaged}"
                    : string.Empty;

                string status = AggregateGroupStatus(items.Select(x => x.Status).ToList());

                history.Add(new RequestHistoryRowViewModel
                {
                    SetCode           = !string.IsNullOrWhiteSpace(first.SetCode) ? first.SetCode : "—",
                    DateRequested     = first.DateRequested,
                    CartridgeDisplay  = cartridgeDisplay,
                    TotalQty          = items.Sum(x => x.Quantity),
                    ReturnInfo        = returnInfo,
                    FulfillmentMethod = first.DistributionMethod ?? "—",
                    DestinationBranch = first.DestinationBranch ?? "—",
                    Status            = status,
                    // No employee on the Request row = a Dept. Level request.
                    EmployeeName      = string.IsNullOrWhiteSpace(first.DestinationEmployeeName) || first.DestinationEmployeeName == "—"
                                        ? "Dept. Level"
                                        : first.DestinationEmployeeName,
                    Department        = first.DestinationDepartment ?? "—",
                    Company           = first.DestinationCompany ?? "—",
                    Remarks           = items.Select(x => {
                                            var full = x.FullRemarks;
                                            if (string.IsNullOrWhiteSpace(full)) return null;
                                            var sep = full.IndexOf(" | ", StringComparison.Ordinal);
                                            return sep >= 0 ? full.Substring(sep + 3).Trim() : null;
                                        }).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)) ?? string.Empty,
                    ReqIds            = items.Select(x => x.ReqId).ToList(),
                    Items             = items.Select(x => new RequestDetailItemViewModel
                    {
                        CartridgeModel = x.CartridgeName ?? x.ItemName ?? "—",
                        Qty            = x.Quantity,
                        GoodQty        = x.GoodEmptyQty,
                        DamagedQty     = x.DamagedEmptyQty
                    }).ToList()
                });
            }

            return history;
        }

        /// <summary>
        /// Filters an already-built history list in memory — the full result set is loaded
        /// from SQL either way (BuildMyRequestsHistory has no filter params), so this is a
        /// display-layer filter, not a query optimization. Search matches Set Code, cartridge/
        /// item display, employee, department, company, and remarks.
        /// </summary>
        private static List<RequestHistoryRowViewModel> FilterMyRequestsHistory(
            List<RequestHistoryRowViewModel> history, string? search, string? status)
        {
            IEnumerable<RequestHistoryRowViewModel> filtered = history;

            if (!string.IsNullOrWhiteSpace(status))
                filtered = filtered.Where(h => string.Equals(h.Status, status, StringComparison.OrdinalIgnoreCase));

            if (!string.IsNullOrWhiteSpace(search))
            {
                string q = search.Trim();
                filtered = filtered.Where(h =>
                    Contains(h.SetCode, q) || Contains(h.CartridgeDisplay, q) || Contains(h.EmployeeName, q) ||
                    Contains(h.Department, q) || Contains(h.Company, q) || Contains(h.Remarks, q));
            }

            return filtered.ToList();
        }

        private static bool Contains(string? haystack, string needle) =>
            !string.IsNullOrEmpty(haystack) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Gets the details of a specific request.
        /// </summary>
        [HttpGet]
        public IActionResult Details(int id)
        {
            var request = _portalService.GetRequestStatus(id);
            if (request == null)
            {
                return NotFound();
            }

            return View(request);
        }

        /// <summary>
        /// AJAX endpoint to get branches by company.
        /// NOTE: Not used in current implementation (dropdowns are independent)
        /// but kept for future use if filtering is needed.
        /// </summary>
        [HttpGet]
        public IActionResult GetBranchesByCompany(int companyId)
        {
            var branches = _portalService.GetBranchesByCompany(companyId);
            return Json(branches);
        }

        /// <summary>
        /// AJAX endpoint to get departments by company.
        /// NOTE: Not used in current implementation (dropdowns are independent)
        /// but kept for future use if filtering is needed.
        /// </summary>
        [HttpGet]
        public IActionResult GetDepartmentsByCompany(int companyId)
        {
            var departments = _portalService.GetDepartmentsByCompany(companyId);
            return Json(departments);
        }

        /// <summary>
        /// AJAX endpoint to get cartridge by model number (for auto-select).
        /// TRANSLATED FROM: RequesterPortalForm.TryAutoSelectCartridgeByModel()
        /// </summary>
        [HttpGet]
        public IActionResult FindCartridgeByModel(string model)
        {
            if (string.IsNullOrWhiteSpace(model))
            {
                return Json(new { found = false });
            }

            var cartridges = _portalService.GetCartridgeItems();
            var q = model.Trim().ToUpperInvariant();

            // Exact match first
            var match = cartridges.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.ModelNumber) &&
                c.ModelNumber.Trim().ToUpperInvariant() == q);

            // Partial match if no exact match
            if (match == null)
            {
                match = cartridges.FirstOrDefault(c =>
                    (!string.IsNullOrWhiteSpace(c.ModelNumber) && c.ModelNumber.ToUpperInvariant().Contains(q)) ||
                    (!string.IsNullOrWhiteSpace(c.ItemName) && c.ItemName.ToUpperInvariant().Contains(q)));
            }

            if (match != null)
            {
                return Json(new { found = true, itemId = match.ItemId, displayName = match.DisplayName });
            }

            return Json(new { found = false });
        }

    }
}
