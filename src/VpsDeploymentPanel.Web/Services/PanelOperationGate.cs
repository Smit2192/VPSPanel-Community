namespace VpsDeploymentPanel.Web.Services;

// Configuration writes may run during background work. Recovery and other
// administrator requests still exclude configuration writes.
[AttributeUsage(AttributeTargets.Method)]
public sealed class ConfigurationWriteAttribute : Attribute { }

public sealed class PanelOperationGate
{
    private readonly SemaphoreSlim semaphore = new(1, 1);
    private readonly SemaphoreSlim administrator = new(1, 1);

    public async Task<IDisposable> EnterAsync(CancellationToken token)
    {
        await semaphore.WaitAsync(token);
        return new Lease(semaphore);
    }

    public async Task<IDisposable> EnterAdministratorAsync(bool configurationOnly, CancellationToken token)
    {
        // Take the background lock first so a request waiting on a deployment
        // does not keep a configuration write from entering.
        var operation = configurationOnly ? null : await EnterAsync(token);
        try
        {
            await administrator.WaitAsync(token);
            return new Lease(administrator, operation);
        }
        catch
        {
            operation?.Dispose();
            throw;
        }
    }

    private sealed class Lease(SemaphoreSlim semaphore, IDisposable? operation = null) : IDisposable
    {
        public void Dispose()
        {
            semaphore.Release();
            operation?.Dispose();
        }
    }
}
