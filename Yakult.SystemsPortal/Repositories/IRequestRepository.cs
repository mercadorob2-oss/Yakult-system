using Yakult.SystemsPortal.Models;

namespace Yakult.SystemsPortal.Repositories
{
    /// <summary>
    /// Repository interface for Request data access.
    /// Connects directly to the database.
    /// </summary>
    public interface IRequestRepository
    {
        int AddRequest(RequestDto request);
        RequestDto? GetRequestById(int reqId);
    }
}
