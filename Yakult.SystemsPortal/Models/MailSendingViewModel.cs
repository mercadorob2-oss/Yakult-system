namespace Yakult.SystemsPortal.Models;

/// <summary>Developer page that pauses or resumes every email this portal would send.</summary>
public sealed class MailSendingViewModel
{
    /// <summary>False until Migration_MailSendingPause_CreateTable.sql has run on this portal's database.</summary>
    public bool TableReady { get; init; }

    /// <summary>True while the switch is paused.</summary>
    public bool Paused { get; init; }
}
