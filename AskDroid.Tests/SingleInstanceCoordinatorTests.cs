using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public sealed class SingleInstanceCoordinatorTests
{
    [Fact]
    public void SignalBeforeListenerStarts_IsDeliveredToFirstInstance()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var mutexName = $@"Local\AskDroid-Test-Mutex-{suffix}";
        var eventName = $@"Local\AskDroid-Test-Event-{suffix}";
        using var activated = new ManualResetEvent(initialState: false);
        using var first = SingleInstanceCoordinator.Create(mutexName, eventName);

        Assert.True(first.IsFirstInstance);

        using (var second = SingleInstanceCoordinator.Create(mutexName, eventName))
        {
            Assert.False(second.IsFirstInstance);
            second.SignalExistingInstance();
        }

        first.StartListening(() => activated.Set());

        Assert.True(activated.WaitOne(TimeSpan.FromSeconds(5)));
    }
}
