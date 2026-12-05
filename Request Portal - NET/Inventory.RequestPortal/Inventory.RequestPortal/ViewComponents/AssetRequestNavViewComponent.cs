using Microsoft.AspNetCore.Mvc;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.ViewComponents
{
    /// <summary>
    /// Renders the Asset Requests entry in the navigation sidebar (mode "nav") or as a card on
    /// the Portal Hub (mode "hubcard"). It resolves the user's asset roles itself (session
    /// cached), so no existing controller has to set extra ViewBag flags. Users with no asset
    /// role see nothing, so the cartridge experience is unchanged for them.
    /// </summary>
    public class AssetRequestNavViewComponent : ViewComponent
    {
        private readonly IAssetAccessService _access;

        public AssetRequestNavViewComponent(IAssetAccessService access)
        {
            _access = access;
        }

        public async Task<IViewComponentResult> InvokeAsync(string mode = "nav")
        {
            AssetAccessInfo access;
            try
            {
                access = await _access.GetAccessAsync();
            }
            catch
            {
                // A lookup failure must never break the page the nav is embedded in.
                return Content(string.Empty);
            }

            if (!access.HasAnyRole) return Content(string.Empty);

            if (string.Equals(mode, "hubcard", StringComparison.OrdinalIgnoreCase))
                return View("HubCard", access);

            string controller = ViewContext.RouteData.Values["controller"]?.ToString() ?? string.Empty;
            string action = ViewContext.RouteData.Values["action"]?.ToString() ?? string.Empty;
            ViewData["InAssetArea"] = controller.Equals("AssetRequest", StringComparison.OrdinalIgnoreCase);
            ViewData["CurrentAction"] = action;
            ViewData["CurrentRole"] = ViewContext.HttpContext.Request.Query["role"].ToString();
            return View("Default", access);
        }
    }
}
