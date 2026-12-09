using System.Net.Sockets;
using System.Text;

namespace Inventory.RequestPortal.Services
{
    /// <summary>What a mail server said when the portal connected to it. No login is tried and no mail is sent.</summary>
    public sealed class SmtpCheckResult
    {
        public bool Reachable { get; init; }
        public string? Banner { get; init; }
        public List<string> Capabilities { get; init; } = new();
        public bool OffersStartTls { get; init; }
        public bool OffersLogin { get; init; }
        public long Milliseconds { get; init; }
        public string? Error { get; init; }
    }

    public interface ISmtpConnectionChecker
    {
        /// <summary>Ports a mail server normally listens on. The check refuses any other port.</summary>
        static readonly int[] AllowedPorts = { 25, 465, 587, 2525 };
        Task<SmtpCheckResult> CheckAsync(string host, int port);
    }

    /// <summary>
    /// Connects to a mail server, reads its greeting and asks what it offers (EHLO), then says goodbye.
    /// It is for developers on the SMTP settings page: it answers "can the portal's server reach this mail server,
    /// and does it want a login?". It stops before any mail is addressed.
    /// </summary>
    public sealed class SmtpConnectionChecker : ISmtpConnectionChecker
    {
        private const int StepTimeoutMs = 8000;
        private readonly ILogger<SmtpConnectionChecker> _logger;

        public SmtpConnectionChecker(ILogger<SmtpConnectionChecker> logger) { _logger = logger; }

        public async Task<SmtpCheckResult> CheckAsync(string host, int port)
        {
            host = (host ?? string.Empty).Trim();
            if (host.Length == 0 || host.Length > 255) return Fail("Enter the mail server's name or address.");
            if (!ISmtpConnectionChecker.AllowedPorts.Contains(port))
                return Fail($"The check only tries the usual mail ports ({string.Join(", ", ISmtpConnectionChecker.AllowedPorts)}).");

            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var client = new TcpClient();
            try
            {
                using var connectTimeout = new CancellationTokenSource(StepTimeoutMs);
                await client.ConnectAsync(host, port, connectTimeout.Token);
            }
            catch (OperationCanceledException)
            {
                return Fail($"No answer from {host}:{port} within {StepTimeoutMs / 1000} seconds. A firewall may be blocking port {port} from this server.", clock.ElapsedMilliseconds);
            }
            catch (SocketException ex)
            {
                return Fail($"Could not connect to {host}:{port}: {ex.SocketErrorCode}.", clock.ElapsedMilliseconds);
            }
            catch (Exception ex)
            {
                _logger.LogInformation(ex, "[AssetEmail] SMTP connection check to {Host}:{Port} failed.", host, port);
                return Fail($"Could not connect to {host}:{port}: {ex.Message}", clock.ElapsedMilliseconds);
            }

            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                using var writer = new StreamWriter(stream, new ASCIIEncoding()) { NewLine = "\r\n", AutoFlush = true };

                var banner = await ReadReplyAsync(reader);
                if (banner.Count == 0) return Fail($"Connected to {host}:{port}, but the server said nothing.", clock.ElapsedMilliseconds);
                if (!banner[0].StartsWith("220")) return Fail($"Connected, but the server did not greet like a mail server: {Clean(banner[0])}", clock.ElapsedMilliseconds);

                await writer.WriteLineAsync("EHLO portal-check.local");
                var ehlo = await ReadReplyAsync(reader);
                var caps = ehlo.Skip(1).Select(l => Clean(l.Length > 4 ? l[4..] : l)).Where(l => l.Length > 0).ToList();

                try { await writer.WriteLineAsync("QUIT"); } catch { /* the server may already have closed */ }

                return new SmtpCheckResult
                {
                    Reachable = true,
                    Banner = Clean(banner[0].Length > 4 ? banner[0][4..] : banner[0]),
                    Capabilities = caps,
                    OffersStartTls = caps.Any(c => c.Equals("STARTTLS", StringComparison.OrdinalIgnoreCase)),
                    OffersLogin = caps.Any(c => c.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase)),
                    Milliseconds = clock.ElapsedMilliseconds
                };
            }
            catch (Exception ex)
            {
                _logger.LogInformation(ex, "[AssetEmail] SMTP greeting check to {Host}:{Port} failed.", host, port);
                return Fail($"Connected to {host}:{port}, but the conversation failed: {ex.Message}", clock.ElapsedMilliseconds);
            }
        }

        private static async Task<List<string>> ReadReplyAsync(StreamReader reader)
        {
            var lines = new List<string>();
            using var cts = new CancellationTokenSource(StepTimeoutMs);
            try
            {
                while (true)
                {
                    var line = await reader.ReadLineAsync(cts.Token);
                    if (line == null) break;
                    lines.Add(line);
                    if (line.Length < 4 || line[3] != '-') break;
                    if (lines.Count >= 40) break;
                }
            }
            catch (OperationCanceledException) { /* a slow server: return what arrived */ }
            return lines;
        }

        /// <summary>Printable text only, and short enough to show on a page.</summary>
        private static string Clean(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s ?? string.Empty) if (c >= ' ' && c < 127) sb.Append(c);
            var text = sb.ToString().Trim();
            return text.Length > 200 ? text[..200] : text;
        }

        private static SmtpCheckResult Fail(string message, long ms = 0) => new() { Reachable = false, Error = message, Milliseconds = ms };
    }
}
