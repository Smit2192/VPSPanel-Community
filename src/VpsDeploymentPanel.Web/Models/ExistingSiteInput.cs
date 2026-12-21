using System.ComponentModel.DataAnnotations;
namespace VpsDeploymentPanel.Web.Models;
public sealed class ExistingSiteInput
{
    public Guid? Id { get; set; }
    [Required, StringLength(80)] public string Name { get; set; } = "";
    [Required, StringLength(1000)] public string HealthCheckUrl { get; set; } = "";
}
