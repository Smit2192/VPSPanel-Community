using System.ComponentModel.DataAnnotations;
namespace VpsDeploymentPanel.Web.Models;
public sealed class EmailAlertConfiguration
{
    public int Id { get; set; }
    public bool Enabled { get; set; }
    [Required, MaxLength(253)] public string Host { get; set; } = "";
    [Range(1, 65535)] public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    [MaxLength(320)] public string? Username { get; set; }
    public string? ProtectedPassword { get; set; }
    [Required, EmailAddress, MaxLength(320)] public string FromAddress { get; set; } = "";
    [Required, MaxLength(2000)] public string Recipients { get; set; } = "";
    public bool CriticalOnly { get; set; }
    public bool SendRecovery { get; set; } = true;
    public long LastProcessedEventId { get; set; }
    public DateTimeOffset? LastSentAt { get; set; }
    public DateTimeOffset? LastAttemptAt { get; set; }
    [MaxLength(500)] public string? LastError { get; set; }
}
public sealed class EmailSettingsInput
{
    public bool Enabled { get; set; }
    [Required, MaxLength(253)] public string Host { get; set; } = "";
    [Range(1,65535)] public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    [MaxLength(320)] public string? Username { get; set; }
    [MaxLength(1000), DataType(DataType.Password)] public string? Password { get; set; }
    public bool ClearPassword { get; set; }
    [Required, EmailAddress, MaxLength(320)] public string FromAddress { get; set; } = "";
    [Required, MaxLength(2000)] public string Recipients { get; set; } = "";
    public bool CriticalOnly { get; set; }
    public bool SendRecovery { get; set; } = true;
}
