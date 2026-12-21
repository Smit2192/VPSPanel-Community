using VpsDeploymentPanel.Web.Services;

namespace VpsDeploymentPanel.Tests;

public sealed class ProjectSetupDefaultsTests
{
    [Fact]
    public void SuggestedPortsSkipExistingAssignmentsAndStayDistinct()
    {
        Assert.Equal([5002, 5004], ProjectSetupDefaults.SuggestPorts([5001, 5003, 5001, 65535]));
    }

    [Fact]
    public void ExhaustedPortRangeDoesNotSuggestAnOccupiedOrInvalidPort()
    {
        Assert.Empty(ProjectSetupDefaults.SuggestPorts(Enumerable.Range(5001, 65535 - 5001 + 1)));
    }
}
