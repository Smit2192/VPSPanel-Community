namespace VpsDeploymentPanel.Web.Services;

public static class EnvironmentVariableUpdates
{
    public static Dictionary<string, string> Apply(IReadOnlyDictionary<string, string> current,
        IReadOnlyDictionary<string, string> changes, IEnumerable<string> removals)
    {
        var result = new Dictionary<string, string>(current, StringComparer.Ordinal);
        foreach (var (key, value) in changes)
            if (value.Length > 0) result[key] = value;
        foreach (var key in removals) result.Remove(key);
        return result;
    }
}
