using Inventory.RequestPortal.Models.ViewModels;

namespace Inventory.RequestPortal.Services
{
    /// <summary>
    /// Asset Management (receive, issue, return) writes to the real inventory, so it has an off switch:
    /// AssetManagement:Enabled in the configuration. IT department staff and developers can use it when it is on.
    /// </summary>
    public interface IAssetManagementGate
    {
        bool Enabled { get; }
        bool CanUse(AssetAccessInfo access);
    }

    public class AssetManagementGate : IAssetManagementGate
    {
        private readonly IConfiguration _configuration;

        public AssetManagementGate(IConfiguration configuration) { _configuration = configuration; }

        public bool Enabled => _configuration.GetValue<bool>("AssetManagement:Enabled");

        public bool CanUse(AssetAccessInfo access) => Enabled && access.CanManageAssets;
    }
}
