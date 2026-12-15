using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Yakult.SystemsPortal.Extensions;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Repositories;
using Yakult.SystemsPortal.Services;

namespace Yakult.SystemsPortal.Controllers;

/// <summary>
/// The asset forms under Request Forms: New Item and Replacement, plus the status page for a
/// request. Submissions land in dbo.AssetRequest, first with the department Supervisor (PendingSupervisor), or with the Manager (PendingManager) or IT (PendingIT) when earlier steps do not apply. Then Manager approval, IT review and Comptroller approval follow in the Request Portal.
/// and Comptroller approval are done in the Request Portal.
/// </summary>
[Authorize]
[Route("RequestForms/Assets")]
public sealed class AssetRequestController : Controller
{
    private readonly IAssetRequestRepository _repository;
    private readonly IRequesterResolver _requesters;
    private readonly IHelpItRepository _helpIt;
    private readonly IRequestFormsNotificationService _mail;
    private readonly IAssetApproverEmailService _approverMail;
        private readonly IAssetAssessmentEmailService _assessmentMail;
    private readonly IDemoModeService _demo;
    private readonly ILogger<AssetRequestController> _logger;

    private const string SessionCountKey = "RequestForms:Count";
    private const string SessionLastKey = "RequestForms:Last";

    public AssetRequestController(
        IAssetRequestRepository repository,
        IRequesterResolver requesters,
        IHelpItRepository helpIt,
        IRequestFormsNotificationService mail,
        IAssetApproverEmailService approverMail,
          IAssetAssessmentEmailService assessmentMail,
        IDemoModeService demo,
        ILogger<AssetRequestController> logger)
    {
        _mail = mail;
        _approverMail = approverMail;
        _assessmentMail = assessmentMail;
        _demo = demo;
        _repository = repository;
        _requesters = requesters;
        _helpIt = helpIt;
        _logger = logger;
    }

    [HttpGet("")]
    public IActionResult Index() => RedirectToAction("Index", "RequestForms");

    // ── The asset request form (New item or Replacement on one page) ─────────

    // The two IT forms are separate pages. They share one view and one submit action;
    // the type is fixed by the page and travels in a hidden field.

    [HttpGet("NewItem")]
    public Task<IActionResult> NewItem() => ShowFormAsync("New");

    [HttpGet("Replacement")]
    public Task<IActionResult> Replacement() => ShowFormAsync("Replacement");

    /// <summary>Old single-form links go to the matching separate form.</summary>
    [HttpGet("Form")]
    public IActionResult Form(string? type) =>
        string.Equals(type, "replacement", StringComparison.OrdinalIgnoreCase)
            ? RedirectToAction(nameof(Replacement))
            : RedirectToAction(nameof(NewItem));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CompleteAssessment(AssessmentCompleteInput input)
    {
        if (_demo.IsEnabled(HttpContext))
        {
            TempData["RequestFormsSuccess"] = "Demo mode: nothing was saved and nobody was notified.";
            return RedirectToAction(nameof(Details), new { id = input.AssetRequestId });
        }

        var requester = await _requesters.ResolveAsync(User);
        if (requester == null) return RedirectToAction("Index", "RequestForms");

        string reason = (input.Justification ?? string.Empty).Trim();
        string recommendation = (input.ITRecommendation ?? string.Empty).Trim();
        string? error = null;
        if (reason.Length < 10) error = "Please explain why the replacement is needed (at least 10 characters).";
        else if (recommendation.Length < 10) error = "Enter the IT recommendation you were given (at least 10 characters).";

        AssetRequestDetail? detail = null;
        if (error == null)
        {
            detail = await _repository.GetMyRequestAsync(input.AssetRequestId, requester);
            if (detail == null || detail.Status != AssetRequestStatus.PendingAssessment)
                error = "This request is not waiting for an IT assessment any more.";
        }

        AssetRoute? route = null;
        if (error == null)
        {
            route = await _repository.ResolveRouteAsync(requester);
            if (!route.Ready)
                error = "Department Supervisor approval is not switched on yet, so this request cannot be sent. Please contact IT Support.";
        }

        if (error == null && !await _repository.CompleteAssessmentAsync(input.AssetRequestId, requester, reason, recommendation, route!.InitialStatus))
            error = "This request was already completed or changed. Nothing was changed.";

        if (error != null)
        {
            TempData["RequestFormsError"] = error;
            return RedirectToAction(nameof(Details), new { id = input.AssetRequestId });
        }

        string summary = "Replace " + (detail!.Lines.FirstOrDefault()?.ReplacesName ?? "the selected asset")
            + (detail.Lines.Count > 1 ? $" (+{detail.Lines.Count - 1} more)" : string.Empty);
        string detailsUrl = Url.Action(nameof(Details), "AssetRequest", new { id = input.AssetRequestId }, Request.Scheme)!;
        var mail = await NotifyRouteAsync(route!, input.AssetRequestId, detail.RequestNumber, requester, summary, reason, detailsUrl, isReplacement: true);
        _logger.LogInformation("{Requester} completed the IT assessment step of {Number}.", requester.Name, detail.RequestNumber);
        TempData["RequestFormsSuccess"] = $"Your request {detail.RequestNumber} was submitted. {mail.Message}";
        return RedirectToAction(nameof(Details), new { id = input.AssetRequestId });
    }

    /// <summary>Tells the first approvers of a request (bell and email), as the submit step does for a new request.</summary>
    private async Task<RequestFormsNotificationResult> NotifyRouteAsync(
        AssetRoute route, int id, string number, AssetRequester requester, string summary, string justification, string detailsUrl, bool isReplacement)
    {
        string organization = string.Join(", ", new[] { requester.DepartmentName, requester.BranchName }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (route.StartsWithSupervisor)
        {
            await _repository.NotifySupervisorsAsync(id, number, requester.Name, summary);
            await _approverMail.NotifySupervisorsAsync(id, number, requester.Name, organization, summary, isReplacement);
            return new(true, "Your department Supervisor has been notified in the Request Portal. IT receives the request after they sign.");
        }
        if (route.InitialStatus == AssetRequestStatus.PendingManager)
        {
            await _repository.NotifyManagersAsync(id, number, requester.Name, summary);
            await _approverMail.NotifyManagersAsync(id, number, requester.Name, organization, summary, isReplacement);
            return new(true, "Your department Manager has been notified in the Request Portal. IT receives the request after the Manager signs.");
        }
        await _repository.NotifyItAsync(id, number, requester.Name, summary);
        return await _mail.NotifyItAsync(number, isReplacement ? "Replacement" : "New item", requester, summary, justification, detailsUrl);
    }

    private async Task<IActionResult> ShowFormAsync(string requestType)
    {
        ViewData["Title"] = requestType == "Replacement" ? "Request a Replacement" : "Request a New Item";
        bool demo = _demo.IsEnabled(HttpContext);
        var requester = demo ? RequestFormsDemo.Requester(HttpContext.Session.GetString(RequestFormsController.DemoAsKey) == "ad") : await _requesters.ResolveAsync(User);
        if (requester == null) return RedirectToAction("Index", "RequestForms");

        var vm = await BuildFormAsync(requester);
        vm.Input.RequestType = requestType;
        if (demo) FillDemoAnswers(vm.Input, requestType);
        PrefillOrganization(vm.Input, requester);
        return View("Form", vm);
    }
    [HttpPost("Form")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Form(AssetRequestInput input)
    {
        if (_demo.IsEnabled(HttpContext))
        {
            bool isRep = string.Equals(input.RequestType, "Replacement", StringComparison.OrdinalIgnoreCase);
            int demoId = isRep ? -2 : -1;
            if (IsAjax())
            {
                return Json(new
                {
                    requestNumber = "DEMO-0099",
                    type = isRep ? "Replacement" : "New item",
                    summary = (isRep ? "Replace the selected assets" : input.Lines().FirstOrDefault()?.Description) ?? "Demo request",
                    status = AssetRequestStatus.Display(AssetRequestStatus.PendingSupervisor),
                    submittedAt = PortalDisplayTime.Format(DateTime.UtcNow),
                    notificationSent = false,
                    notificationMessage = "Demo mode: nothing was saved and nobody was notified.",
                    detailsUrl = Url.Action(nameof(Details), "AssetRequest", new { id = demoId }),
                    nextFormUrl = Url.Action(isRep ? nameof(Replacement) : nameof(NewItem), "AssetRequest")
                });
            }
            TempData["RequestFormsSuccess"] = "Demo mode: nothing was saved and nobody was notified.";
            return RedirectToAction(nameof(Details), new { id = demoId });
        }

        var requester = await _requesters.ResolveAsync(User);
        if (requester == null) return RedirectToAction("Index", "RequestForms");

        var vm = await BuildFormAsync(requester);
        vm.Input = input;

        bool isReplacement = string.Equals(input.RequestType, "Replacement", StringComparison.OrdinalIgnoreCase);
        bool isNew = string.Equals(input.RequestType, "New", StringComparison.OrdinalIgnoreCase);
        input.RequestType = isReplacement ? "Replacement" : "New";
        ViewData["Title"] = isReplacement ? "Request a Replacement" : "Request a New Item";

        var lines = input.Lines();

        // Picked assets, loaded once, so the form can show every row again after an error.
        var assets = new List<AssetSearchResult>();
        if (isReplacement)
        {
            foreach (var itemId in lines.Where(l => l.ReplacesItemId.HasValue).Select(l => l.ReplacesItemId!.Value).Distinct())
            {
                var found = await _repository.GetAssetAsync(itemId);
                if (found == null)
                    return FormError(vm, "A selected asset could not be found. Search again and pick it from the list.");
                assets.Add(found);
                vm.AssetLabels[found.ItemId] = AssetLabel(found);
            }
        }

        string justification = (input.Justification ?? string.Empty).Trim();
        string? error = null;

        if (!isNew && !isReplacement)
            error = "Choose whether this is a new item or a replacement.";
        error ??= await ValidateCommonAsync(requester, input);
        if (error == null && vm.HasPriorSubmission && !input.ConfirmedRepeatSubmission)
            error = "You already submitted a request in this session. Confirm that this is a separate request before sending another.";
        if (error == null && !ModelState.IsValid)
            error = "One of the answers is too long. Please shorten it and try again.";
        if (error == null && lines.Count > AssetRequestInput.MaxLines)
            error = $"One request can hold up to {AssetRequestInput.MaxLines} {(isReplacement ? "assets" : "items")}. Send the rest as a second request.";
        if (error == null && justification.Length < 10)
            error = isReplacement
                ? "Please explain what is wrong with the assets (at least 10 characters)."
                : "Please explain why you need the items (at least 10 characters).";

        // Row labels say which one is wrong when there are several.
        string Which(int i, string noun) => lines.Count > 1 ? $"{noun} {i + 1}: " : string.Empty;

        if (error == null && isNew)
        {
            for (int i = 0; i < lines.Count && error == null; i++)
            {
                var l = lines[i];
                if (string.IsNullOrWhiteSpace(l.Description)) error = Which(i, "Item") + "Tell us what you need.";
                else if (l.Quantity < 1 || l.Quantity > 100) error = Which(i, "Item") + "The quantity must be between 1 and 100.";
                else if (l.CategoryId.HasValue && vm.Categories.All(c => c.CategoryId != l.CategoryId.Value))
                    error = Which(i, "Item") + "Select a category from the list.";
            }
        }

        if (error == null && isReplacement)
        {
            var seen = new HashSet<int>();
            for (int i = 0; i < lines.Count && error == null; i++)
            {
                var id = lines[i].ReplacesItemId;
                if (!id.HasValue) { error = Which(i, "Asset") + "Pick the asset you want replaced from the list."; break; }
                if (!seen.Add(id.Value)) { error = Which(i, "Asset") + "This asset is already in the request."; break; }
                var open = await _repository.FindOpenReplacementAsync(id.Value);
                if (open != null)
                    error = $"{Which(i, "Asset")}There is already an open request to replace {assets.First(a => a.ItemId == id.Value).Name} ({open}).";
            }
        }

        if (error != null) return FormError(vm, error);

        AssetRoute route;
        try
        {
            route = await _repository.ResolveRouteAsync(requester);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to work out the approval route for {Requester}.", requester.Name);
            return FormError(vm, "Unable to submit the request right now. Please try again or contact IT Support.", StatusCodes.Status500InternalServerError);
        }
        if (!route.Ready)
            return FormError(vm, "Department Supervisor approval is not switched on yet, so this request cannot be sent. Please contact IT Support.");

        try
        {
            int id;
            string number;
            string summary;
            if (isReplacement)
            {
                var ordered = lines.Select(l => assets.First(a => a.ItemId == l.ReplacesItemId!.Value)).ToList();
                // A replacement follows the same approval route as a new item. The IT Secretary decides the item after the approvals.
                (id, number) = await _repository.CreateAssessmentRequestAsync(requester, ordered, justification, route!.InitialStatus);
                summary = "Replace " + ordered[0].Name + (ordered.Count > 1 ? $" (+{ordered.Count - 1} more)" : string.Empty);
            }
            else
            {
                (id, number) = await _repository.CreateNewItemRequestAsync(requester, new NewItemRequestInput
                {
                    Lines = lines.Select(l => new NewItemLine
                    {
                        CategoryId = l.CategoryId,
                        Description = l.Description,
                        Model = l.Model,
                        Quantity = l.Quantity
                    }).ToList(),
                    Justification = justification
                }, route.InitialStatus);
                summary = $"{lines[0].Description!.Trim()} x {lines[0].Quantity}" + (lines.Count > 1 ? $" (+{lines.Count - 1} more)" : string.Empty);
            }
            _logger.LogInformation("{Requester} submitted {Type} asset request {Number}.", requester.Name, input.RequestType, number);
            string detailsUrl = Url.Action(nameof(Details), "AssetRequest", new { id }, Request.Scheme)!;
            RequestFormsNotificationResult mail;
            if (isReplacement)
            {
                mail = await _assessmentMail.SendAsync(id, number, requester.Name,
                    string.Join(", ", new[] { requester.DepartmentName, requester.BranchName }.Where(x => !string.IsNullOrWhiteSpace(x))),
                    justification, assets.Select(a => a.Name).ToList());
            }
            else if (route.StartsWithSupervisor)
            {
                // IT only receives the request after the department Supervisor has signed it.
                await _repository.NotifySupervisorsAsync(id, number, requester.Name, summary);
                await _approverMail.NotifySupervisorsAsync(id, number, requester.Name,
                    string.Join(", ", new[] { requester.DepartmentName, requester.BranchName }.Where(x => !string.IsNullOrWhiteSpace(x))),
                    summary, isReplacement);
                mail = new(true, "Your department Supervisor has been notified in the Request Portal. IT receives the request after they sign.");
            }
            else if (route.InitialStatus == AssetRequestStatus.PendingManager)
            {
                // The requester's Manager signs first: the Supervisor step is skipped for an approver position, or the department has no Supervisor.
                await _repository.NotifyManagersAsync(id, number, requester.Name, summary);
                await _approverMail.NotifyManagersAsync(id, number, requester.Name,
                    string.Join(", ", new[] { requester.DepartmentName, requester.BranchName }.Where(x => !string.IsNullOrWhiteSpace(x))),
                    summary, isReplacement);
                mail = new(true, "Your department Manager has been notified in the Request Portal. IT receives the request after the Manager signs.");
            }
            else
            {
                await _repository.NotifyItAsync(id, number, requester.Name, summary);
                mail = await _mail.NotifyItAsync(number, isReplacement ? "Replacement" : "New item", requester, summary, justification, detailsUrl);
            }

            HttpContext.Session.SetInt32(SessionCountKey, (HttpContext.Session.GetInt32(SessionCountKey) ?? 0) + 1);
            HttpContext.Session.SetString(SessionLastKey, number);

            string done = route.InitialStatus switch
            {
                AssetRequestStatus.PendingSupervisor => $"Your request {number} was submitted. Your department Supervisor approves it first. Then the Manager, the IT Secretary, IT, the IT Manager, the Comptroller and Materials follow, skipping any step that does not apply to you.",
                AssetRequestStatus.PendingManager => $"Your request {number} was submitted. Your Manager approves it first. Then the IT Secretary, IT, the IT Manager, the Comptroller and Materials follow.",
                _ => $"Your request {number} was submitted. The IT Secretary decides the item next, then IT reviews it, the IT Manager signs, the Comptroller approves, and Materials completes the purchase request."
            };

            if (IsAjax())
            {
                return Json(new
                {
                    requestNumber = number,
                    type = isReplacement ? "Replacement" : "New item",
                    summary,
                    status = AssetRequestStatus.Display(route.InitialStatus),
                    submittedAt = PortalDisplayTime.Format(DateTime.UtcNow),
                    notificationSent = mail.Sent,
                    notificationMessage = mail.Message,
                    detailsUrl = Url.Action(nameof(Details), "AssetRequest", new { id }),
                    nextFormUrl = Url.Action(isReplacement ? nameof(Replacement) : nameof(NewItem), "AssetRequest")
                });
            }

            TempData["RequestFormsSuccess"] = done;
            return RedirectToAction(nameof(Details), new { id });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to submit asset request for {Requester}.", requester.Name);
            return FormError(vm, "Unable to submit the request right now. Please try again or contact IT Support.", StatusCodes.Status500InternalServerError);
        }
    }

    private bool IsAjax() =>
        Request.Headers.TryGetValue("X-Requested-With", out var v)
        && string.Equals(v.ToString(), "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);

    /// <summary>The review dialog shows the message in place; a normal post re-renders the form with it.</summary>
    private IActionResult FormError(AssetRequestFormViewModel vm, string message, int statusCode = StatusCodes.Status400BadRequest)
    {
        if (IsAjax()) return StatusCode(statusCode, new { error = message });
        vm.ErrorMessage = message;
        return View("Form", vm);
    }
    /// <summary>Asset picker for the Replacement part of the form. Signed-in employees only.</summary>
    [HttpGet("SearchAssets")]
    public async Task<IActionResult> SearchAssets(string? term)
    {
        var requester = await _requesters.ResolveAsync(User);
        if (requester == null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(term) || term.Trim().Length < 2)
            return Json(Array.Empty<object>());

        var results = await _repository.SearchAssetsAsync(term, requester.EmployeeId, requester.DepartmentId, 20);
        return Json(results.Select(r => new
        {
            itemId = r.ItemId,
            label = AssetLabel(r),
            name = r.Name,
            serialNumber = r.SerialNumber,
            modelNumber = r.ModelNumber,
            category = r.Category,
            group = r.Rank switch { 0 => "Assigned to you", 1 => "Your department", _ => "Other assets" }
        }));
    }

    // ── Status page ──────────────────────────────────────────────────────────

    [HttpGet("Details/{id:int}")]
    public async Task<IActionResult> Details(int id)
    {
        ViewData["Title"] = "Request status";
        if (RequestFormsDemo.IsDemoId(id))
        {
            var sample = _demo.IsEnabled(HttpContext) ? RequestFormsDemo.Detail(id) : null;
            return sample == null ? NotFound() : View(sample);
        }

        var requester = await _requesters.ResolveAsync(User);
        if (requester == null) return RedirectToAction("Index", "RequestForms");

        var detail = await _repository.GetMyRequestAsync(id, requester);
        if (detail == null) return NotFound();
        return View(detail);
    }

    [HttpPost("Cancel/{id:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Cancel(int id)
    {
        if (RequestFormsDemo.IsDemoId(id))
        {
            TempData["RequestFormsError"] = "Demo requests cannot be changed.";
            return RedirectToAction(nameof(Details), new { id });
        }

        var requester = await _requesters.ResolveAsync(User);
        if (requester == null) return RedirectToAction("Index", "RequestForms");

        bool cancelled = await _repository.CancelAsync(id, requester);
        TempData[cancelled ? "RequestFormsSuccess" : "RequestFormsError"] = cancelled
            ? "Your request was cancelled."
            : "This request can no longer be cancelled because IT has already reviewed it.";
        return RedirectToAction(nameof(Details), new { id });
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private async Task<AssetRequestFormViewModel> BuildFormAsync(AssetRequester requester) => new()
    {
        Requester = requester,
        Categories = await _repository.GetCategoriesAsync(),
        ShowOrganizationPicker = requester.IsAdAccount,
        HasPriorSubmission = (HttpContext.Session.GetInt32(SessionCountKey) ?? 0) > 0,
        PriorRequestNumber = HttpContext.Session.GetString(SessionLastKey),
        OrganizationOptions = requester.IsAdAccount
            ? await _helpIt.GetOrganizationOptionsAsync()
            : Array.Empty<HelpItOrganizationCompanyOption>()
    };

    /// <summary>Pre-selects the dropdowns when an AD account's email matched exactly one employee.</summary>
    private static void PrefillOrganization(OrganizationInput input, AssetRequester requester)
    {
        if (!requester.IsAdAccount) return;
        input.CompanyId ??= requester.CompanyId;
        input.DepartmentId ??= requester.DepartmentId;
        input.BranchId ??= requester.BranchId;
    }

    /// <summary>
    /// Checks the things every asset form shares: the explicit confirmation, a usable organization,
    /// and, for AD accounts, the company / department / branch picked in the dropdowns.
    /// Returns an error message, or null when the requester is ready to submit.
    /// </summary>
    private async Task<string?> ValidateCommonAsync(AssetRequester requester, OrganizationInput input)
    {
        if (!input.ConfirmedSubmission)
            return "Review your request and select Confirm & submit before it is sent.";

        if (requester.IsAdAccount)
        {
            if (!await _repository.SupportsAdRequestersAsync())
                return "Requests from network accounts are not switched on yet. Please contact IT Support, or sign in with your employee account.";

            if (!input.CompanyId.HasValue || !input.DepartmentId.HasValue || !input.BranchId.HasValue)
                return "Select your company, department and branch so the request reaches the right Manager.";

            var selection = await _helpIt.ValidateOrganizationSelectionAsync(
                input.CompanyId.Value, input.DepartmentId, input.BranchId);
            if (selection == null || !selection.DepartmentId.HasValue || !selection.BranchId.HasValue)
                return "That company, department and branch combination is not valid. Choose them again from the lists.";

            requester.CompanyId = selection.CompanyId;
            requester.CompanyName = selection.CompanyName;
            requester.DepartmentId = selection.DepartmentId;
            requester.DepartmentName = selection.DepartmentName;
            requester.BranchId = selection.BranchId;
            requester.BranchName = selection.BranchName;
            return null;
        }

        if (!requester.HasOrganization)
            return "Your employee record has no department, so a request cannot be routed. Please contact IT Support.";

        return null;
    }

    /// <summary>Sample answers so the forms can be seen filled in while demo data is on.</summary>
    private static void FillDemoAnswers(AssetRequestInput input, string requestType)
    {
        if (requestType == "Replacement")
        {
            input.Justification = "The computer no longer boots and the hard drive makes a clicking noise.";
        }
        else
        {
            input.Items = new List<AssetLineInput>
            {
                new() { Description = "Desktop computer for a new accounting staff member", Quantity = 2 },
                new() { Description = "Monitor, 24 inch", Quantity = 2 }
            };
            input.Justification = "A new hire starts next month and has no workstation. The old pool PC was retired last quarter.";
        }
    }

    private static string AssetLabel(AssetSearchResult a)
    {
        var parts = new List<string> { a.Name };
        if (!string.IsNullOrWhiteSpace(a.SerialNumber)) parts.Add($"S/N {a.SerialNumber}");
        if (!string.IsNullOrWhiteSpace(a.ModelNumber)) parts.Add(a.ModelNumber!);
        return string.Join(" | ", parts);
    }
}
