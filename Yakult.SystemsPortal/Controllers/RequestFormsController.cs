using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Yakult.SystemsPortal.Models;
using Yakult.SystemsPortal.Repositories;
using Yakult.SystemsPortal.Services;

namespace Yakult.SystemsPortal.Controllers;

/// <summary>
/// "Request Forms": the landing page that lists the forms employees can submit and the status of
/// their own requests. New forms for other departments are added to <see cref="RequestFormCatalog"/>.
///
/// The page itself is open to everyone, so a visitor can see what forms exist before signing in. Each form (in
/// <see cref="AssetRequestController"/>) still requires a sign-in: opening one sends the visitor to the login page,
/// and the login brings them back to that form.
/// </summary>
[AllowAnonymous]
[Route("RequestForms")]
public sealed class RequestFormsController : Controller
{
    private readonly IAssetRequestRepository _assets;
    private readonly IRequesterResolver _requesters;
    private readonly IDemoModeService _demo;
    private readonly IRequesterPortalService _cartridges;

    public RequestFormsController(IAssetRequestRepository assets, IRequesterResolver requesters, IDemoModeService demo, IRequesterPortalService cartridges)
    {
        _assets = assets;
        _requesters = requesters;
        _demo = demo;
        _cartridges = cartridges;
    }

    public const string DemoAsKey = "RequestForms:DemoAs";

    [HttpGet("")]
    public async Task<IActionResult> Index(string? demoAs = null)
    {
        ViewData["Title"] = "Request Forms";

        // A visitor who is not signed in sees the forms that exist, and nothing personal.
        if (User.Identity?.IsAuthenticated != true)
            return View(new RequestFormsIndexViewModel { IsSignedOut = true });

        if (_demo.IsEnabled(HttpContext) && (demoAs == "ad" || demoAs == "employee"))
            HttpContext.Session.SetString(DemoAsKey, demoAs);

        // "View demo data": show sample requests in every status instead of the employee's own.
        if (_demo.IsEnabled(HttpContext))
        {
            bool ad = HttpContext.Session.GetString(DemoAsKey) == "ad";
            var demoRequests = RequestFormsDemo.List();
            return View(new RequestFormsIndexViewModel
            {
                IsDemoData = true,
                Requester = RequestFormsDemo.Requester(ad),
                Requests = demoRequests,
                AllRequests = demoRequests.Select(ToListItem).ToList()
            });
        }

        var requester = await _requesters.ResolveAsync(User);
        if (requester == null)
        {
            return View(new RequestFormsIndexViewModel
            {
                NotLinkedMessage = "Your account is not linked to an employee record and is not a network (Active Directory) sign-in, " +
                                   "so request forms are not available. Please contact IT Support."
            });
        }

        var assetRequests = await _assets.GetMyRequestsAsync(requester);
        var cartridgeRequests = GetMyCartridgeRequests(requester);
        return View(new RequestFormsIndexViewModel
        {
            Requester = requester,
            Requests = assetRequests,
            CartridgeRequests = cartridgeRequests,
            AllRequests = assetRequests.Select(ToListItem)
                .Concat(cartridgeRequests.Select(ToListItem))
                .OrderByDescending(r => r.CreatedDate)
                .ToList()
        });
    }

    private static MyRequestListItem ToListItem(AssetRequestListItem r) => new()
    {
        Number = r.RequestNumber,
        TypeLabel = r.IsReplacement ? "Replacement" : "New item",
        IsReplacement = r.IsReplacement,
        StatusLabel = AssetRequestStatus.Short(r.Status),
        Tone = AssetRequestStatus.Tone(r.Status),
        Group = AssetRequestStatus.IsOpen(r.Status) ? "open" : r.Status == AssetRequestStatus.Approved ? "approved" : "closed",
        ItemSummary = r.ItemSummary,
        CreatedDate = r.CreatedDate,
        Controller = "AssetRequest",
        Action = "Details",
        RouteId = r.AssetRequestId,
        ShowProgress = true,
        ProgressStep = AssetRequestStatus.ProgressStep(r.Status)
    };

    private static MyRequestListItem ToListItem(CartridgeRequestListItem c)
    {
        string upper = (c.Status ?? string.Empty).ToUpperInvariant();
        bool fulfilled = upper.Contains("FULFILLED") && !upper.Contains("UNFULFILLED") || upper.Contains("COMPLETED");
        bool closed = upper.Contains("REJECT") || upper.Contains("CANCEL") || upper.Contains("UNFULFILLED");
        return new MyRequestListItem
        {
            Number = c.NumberDisplay,
            TypeLabel = "Cartridge",
            StatusLabel = c.Status,
            Tone = fulfilled ? "ok" : closed ? "bad" : "wait",
            Group = fulfilled ? "approved" : closed ? "closed" : "open",
            ItemSummary = c.ItemSummary,
            CreatedDate = c.CreatedDate,
            Branch = string.IsNullOrWhiteSpace(c.DestinationBranch) || c.DestinationBranch == "—" ? null : c.DestinationBranch,
            Controller = "CartridgeRequest",
            Action = "MyRequests",
            RouteId = null
        };
    }

    /// <summary>
    /// The user's own cartridge/consumable submissions for the landing page list, grouped by
    /// submission session like the tracking page. Employees match by portal user id; independent
    /// network accounts (no portal user) match by their stored AD account.
    /// </summary>
    private List<CartridgeRequestListItem> GetMyCartridgeRequests(AssetRequester requester)
    {
        int userId = int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var parsed) ? parsed : 0;
        string? adAccount = requester.IsAdAccount ? requester.AdAccount : null;
        if (userId <= 0 && string.IsNullOrWhiteSpace(adAccount)) return new List<CartridgeRequestListItem>();

        var raw = _cartridges.GetPortalRequestsByUser(userId, adAccount: adAccount);
        return raw
            .GroupBy(x => x.SubmissionSessionId.HasValue ? x.SubmissionSessionId.Value.ToString() : x.ReqId.ToString())
            .OrderByDescending(g => g.Max(x => x.DateCreated))
            .Select(g =>
            {
                var items = g.ToList();
                return new CartridgeRequestListItem
                {
                    NumberDisplay = "#" + string.Join(", #", items.Select(x => x.ReqId)),
                    ItemSummary = string.Join(", ", items.Select(x => x.CartridgeName ?? x.ItemName ?? "—").Distinct()),
                    Status = AggregateGroupStatus(items.Select(x => x.Status).ToList()),
                    CreatedDate = items.Max(x => x.DateCreated),
                    DestinationBranch = items[0].DestinationBranch
                };
            })
            .ToList();
    }

    // Same roll-up as the cartridge tracking page: one status per submission group.
    private static string AggregateGroupStatus(List<string> statuses)
    {
        if (statuses.Count == 0) return string.Empty;
        var upper = statuses.Select(s => s?.ToUpperInvariant() ?? "").ToList();
        bool anyUnfulfilled = upper.Any(s => s == "UNFULFILLED" || s.Contains("PARTIALLY"));
        bool anyFulfilled   = upper.Any(s => s == "FULFILLED" || s == "COMPLETED" || s == "REPLACED");
        bool anyActive      = upper.Any(s => s == "UNDER REVIEW" || s == "PROCESSING");
        if (anyUnfulfilled && (anyFulfilled || anyActive)) return "Partially Fulfilled";
        if (anyUnfulfilled) return "Unfulfilled";
        if (anyFulfilled)   return "Fulfilled";
        return statuses[0];
    }
}
