namespace BluetoothBatteryTray;

internal sealed class SingleInstanceGate : IDisposable
{
    private readonly Mutex mutex;
    private bool ownsMutex = true;

    private SingleInstanceGate(Mutex mutex)
    {
        this.mutex = mutex;
    }

    internal static SingleInstanceGate? TryAcquire(string name)
    {
        var mutex = new Mutex(initiallyOwned: false, name);
        try
        {
            try
            {
                if (!mutex.WaitOne(0))
                {
                    mutex.Dispose();
                    return null;
                }
            }
            catch (AbandonedMutexException)
            {
                // WaitOne grants ownership when the previous owner terminated unexpectedly.
            }

            return new SingleInstanceGate(mutex);
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (!ownsMutex)
            return;

        ownsMutex = false;
        try
        {
            mutex.ReleaseMutex();
        }
        finally
        {
            mutex.Dispose();
        }
    }
}
