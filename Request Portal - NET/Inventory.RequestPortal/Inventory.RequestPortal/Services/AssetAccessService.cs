using Inventory.RequestPortal.Controllers;
using Inventory.RequestPortal.Extensions;
using Inventory.RequestPortal.Models;
using Inventory.RequestPortal.Models.ViewModels;
using Inventory.RequestPortal.Repositories;

namespace Inventory.RequestPortal.Services
{
    /// <summary>
    /// Resolves which asset-request roles (IT, Manager, Comptroller) the signed-in user holds.
    /// The result is cached in the session for a few minutes so the navigation and hub card
    /// do not hit the database on every page.
    /// </summary>
    public interface IAssetAccessService
    {
        UserSessionModel? CurrentUser { get; }
        AssetActor? BuildActor();
        Task<AssetAccessInfo> GetAccessAsync();
        void Invalidate();
    }

    public class AssetAccessService : IAssetAccessService
    {
        private const string SessionKey = "AssetAccess";
        private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(10);

        private readonly IHttpContextAccessor _http;
        private readonly IAssetRequestWebRepository _repo;

        public AssetAccessService(IHttpContextAccessor http, IAssetRequestWebRepository repo)
        {
            _http = http;
            _repo = repo;
        }

        public UserSessionModel? CurrentUser =>
            _http.HttpContext?.Session.GetObject<UserSessionModel>(AccountController.SessionKeyUser);

        public AssetActor? BuildActor()
        {
            var user = CurrentUser;
            if (user == null || !user.IsLoggedIn) return null;

            return new AssetActor
            {
                UserId = user.UserId,
                EmployeeId = user.EmployeeId,
                Name = user.EmployeeName ?? user.UserName,
                Position = user.EmployeePosition,
                CompanyId = user.CompanyId,
                CompanyName = user.CompanyName,
                BranchId = user.BranchId,
                BranchName = user.BranchName,
                DepartmentId = user.DepartmentId,
                IsDeveloper = user.IsDeveloper,
                IsITDepartment = user.IsITDepartment,
                IpAddress = _http.HttpContext?.Connection.RemoteIpAddress?.ToString()
            };
        }

        public async Task<AssetAccessInfo> GetAccessAsync()
        {
            var actor = BuildActor();
            if (actor == null || IsDepartmentAccountSession()) return new AssetAccessInfo();

            var session = _http.HttpContext!.Session;
            var cached = session.GetObject<AssetAccessInfo>(SessionKey);
            if (cached != null
                && cached.UserId == actor.UserId
                && DateTime.UtcNow - cached.LoadedAtUtc < CacheLifetime)
            {
                return cached;
            }

            var info = await _repo.GetAccessAsync(actor);
            info.UserId = actor.UserId;
            info.LoadedAtUtc = DateTime.UtcNow;
            session.SetObject(SessionKey, info);
            return info;
        }

        public void Invalidate() => _http.HttpContext?.Session.Remove(SessionKey);

        // Department (shared) accounts have no employee and never hold approver roles.
        private bool IsDepartmentAccountSession() => CurrentUser?.IsDepartmentAccountSession == true;
    }
}
