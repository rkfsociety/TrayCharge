using Xunit;

namespace BluetoothBatteryTray.Tests;

public sealed class SingleInstanceGateTests
{
    [Fact]
    public void AllowsOnlyOneOwnerAndCanBeAcquiredAgainAfterRelease()
    {
        var name = $@"Local\TrayCharge.Tests.{Guid.NewGuid():N}";
        using var first = SingleInstanceGate.TryAcquire(name);
        Assert.NotNull(first);

        var secondAcquired = true;
        var secondThread = new Thread(() =>
        {
            using var second = SingleInstanceGate.TryAcquire(name);
            secondAcquired = second is not null;
        });
        secondThread.Start();
        secondThread.Join();
        Assert.False(secondAcquired);

        first.Dispose();
        using var third = SingleInstanceGate.TryAcquire(name);
        Assert.NotNull(third);
    }
}
