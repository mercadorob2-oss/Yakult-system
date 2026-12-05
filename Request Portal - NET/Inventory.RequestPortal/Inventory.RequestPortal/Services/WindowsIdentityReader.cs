using System.Security.Claims;
using System.Security.Principal;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.Extensions.Options;
using System.Text.Encodings.Web;

namespace Inventory.RequestPortal.Services
{
    /// <summary>The Windows (Active Directory) account the browser proved, read from the Negotiate handshake.</summary>
    public sealed record WindowsIdentityInfo(string Name, string? SecurityIdentifier);

    /// <summary>
    /// Reads the Windows identity of the current request. A small interface so the sign-in logic can be
    /// tested without a domain controller.
    /// </summary>
    public interface IWindowsIdentityReader
    {
        /// <summary>The identity, or null when the browser has not completed the Windows handshake yet.</summary>
        Task<WindowsIdentityInfo?> ReadAsync(HttpContext httpContext);
    }

    /// <summary>
    /// The portal keeps its own session, so no authentication scheme should run on ordinary requests. ASP.NET Core
    /// adds authentication to every request once a scheme is registered and, with a single scheme, makes it the
    /// default. This do-nothing scheme is the default instead, so Negotiate runs only when the sign-in action asks.
    /// </summary>
    public sealed class SessionOnlyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public const string SchemeName = "RequestPortalSession";

        public SessionOnlyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    public sealed class NegotiateIdentityReader : IWindowsIdentityReader
    {
        public async Task<WindowsIdentityInfo?> ReadAsync(HttpContext httpContext)
        {
            var result = await httpContext.AuthenticateAsync(NegotiateDefaults.AuthenticationScheme);
            if (!result.Succeeded || result.Principal?.Identity?.IsAuthenticated != true) return null;

            var principal = result.Principal;
            string? sid = principal.FindFirst(ClaimTypes.Sid)?.Value;
            if (string.IsNullOrWhiteSpace(sid) && OperatingSystem.IsWindows())
                sid = (principal.Identity as WindowsIdentity)?.User?.Value;

            return new WindowsIdentityInfo(principal.Identity?.Name ?? string.Empty, sid);
        }
    }
}
