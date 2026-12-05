using Microsoft.AspNetCore.Mvc;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Services;

namespace Inventory.RequestPortal.ViewComponents
{
    /// <summary>
    /// Asset Management entry: a sidebar link (mode "nav") or a card on the Portal Hub (mode "hubcard").
    /// Renders nothing unless the feature is switched on and the user is in the IT department.
    /// </summary>
    public class AssetManagementNavViewComponent : ViewComponent
    {
        private readonly IAssetAccessService _access;
        private readonly IAssetManagementGate _gate;

        public AssetManagementNavViewComponent(IAssetAccessService access, IAssetManagementGate gate)
        {
            _access = access;
            _gate = gate;
        }

        public async Task<IViewComponentResult> InvokeAsync(string mode = "nav")
        {
            if (!_gate.Enabled) return Content(string.Empty);

            AssetAccessInfo access;
            try { access = await _access.GetAccessAsync(); }
            catch { return Content(string.Empty); }
            if (!_gate.CanUse(access)) return Content(string.Empty);

            if (string.Equals(mode, "hubcard", StringComparison.OrdinalIgnoreCase))
                return View("HubCard");

            string controller = ViewContext.RouteData.Values["controller"]?.ToString() ?? string.Empty;
            ViewData["InArea"] = controller.Equals("AssetManagement", StringComparison.OrdinalIgnoreCase);
            ViewData["CurrentAction"] = ViewContext.RouteData.Values["action"]?.ToString() ?? string.Empty;
            ViewData["CurrentQueue"] = ViewContext.HttpContext.Request.Query["queue"].ToString();
            return View("Default");
        }
    }
}
