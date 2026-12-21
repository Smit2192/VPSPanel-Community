namespace VpsDeploymentPanel.Web.Services;

public static class ProjectSetupDefaults
{
    public static int[] SuggestPorts(IEnumerable<int> occupied, int count = 2)
    {
        var used = occupied.ToHashSet();
        return Enumerable.Range(5001, 65535 - 5001 + 1).Where(port => !used.Contains(port)).Take(count).ToArray();
    }
}
