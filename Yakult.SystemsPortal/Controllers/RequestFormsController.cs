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

    public RequestFormsController(IAssetRequestRepository assets, IRequesterResolver requesters, IDemoModeService demo)
    {
        _assets = assets;
        _requesters = requesters;
        _demo = demo;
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
            return View(new RequestFormsIndexViewModel { IsDemoData = true, Requester = RequestFormsDemo.Requester(ad), Requests = RequestFormsDemo.List() });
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

        return View(new RequestFormsIndexViewModel
        {
            Requester = requester,
            Requests = await _assets.GetMyRequestsAsync(requester)
        });
    }
}
