using VpsDeploymentPanel.Web.Services;
namespace VpsDeploymentPanel.Tests;
public class EnvironmentVariableUpdatesTests
{
    [Fact]
    public void UpdatingAtLimitDoesNotIncreaseCount()
    {
        var current = Enumerable.Range(0, 200).ToDictionary(i => $"KEY_{i}", _ => "old");
        var result = EnvironmentVariableUpdates.Apply(current, new Dictionary<string, string> { ["KEY_0"] = "new" }, []);
        Assert.Equal(200, result.Count);
        Assert.Equal("new", result["KEY_0"]);
        Assert.Equal("old", current["KEY_0"]);
    }
    [Fact]
    public void RemovalWinsAndBlankValuesKeepExistingValues()
    {
        var result = EnvironmentVariableUpdates.Apply(
            new Dictionary<string, string> { ["KEEP"] = "secret", ["REMOVE"] = "old" },
            new Dictionary<string, string> { ["KEEP"] = "", ["REMOVE"] = "new", ["EMPTY"] = "" }, ["REMOVE"]);
        Assert.Single(result);
        Assert.Equal("secret", result["KEEP"]);
    }
}
