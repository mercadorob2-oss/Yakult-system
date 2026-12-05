using Inventory.RequestPortal.Models;

namespace Inventory.RequestPortal.Repositories
{
    /// <summary>
    /// Repository interface for User authentication.
    /// </summary>
    public interface IUserRepository
    {
        Task<AuthResult> AuthenticateAsync(string username, string password);

        /// <summary>
        /// Finds the portal user linked to a Windows (Active Directory) account by its security identifier, through
        /// dbo.UserAdAccountLink. Null when no account is linked; a failed result when the linked account is not usable.
        /// </summary>
        Task<AuthResult?> AuthenticateWindowsAccountAsync(string securityIdentifier);
        Task<UserAccountDto?> GetAccountAsync(int userId);
        Task<bool> UpdateEmailAsync(int userId, string email);
        Task<bool> ChangePasswordAsync(int userId, string currentPassword, string newPassword);
    }
}
