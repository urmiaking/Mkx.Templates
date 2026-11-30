using Mkx.Templates.Client.Components.UI;

namespace Mkx.Templates.Tests;

public sealed class ToastTests
{
    [Fact]
    public async Task ToastFadesThenDisappearsAutomatically()
    {
        using var service = new ToastService();
        var fading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var removed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        service.Changed += () =>
        {
            var messages = service.Messages;
            if (messages.Count == 0) removed.TrySetResult();
            else if (messages[0].IsDismissing) fading.TrySetResult();
        };
        service.Add("saved", Severity.Success);
        Assert.False(Assert.Single(service.Messages).IsDismissing);
        var started = System.Diagnostics.Stopwatch.StartNew();
        await fading.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(started.Elapsed >= TimeSpan.FromSeconds(4.8));
        await removed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Empty(service.Messages);
    }

    [Fact]
    public void DismissAndCapacityRemainIndependent()
    {
        using var service = new ToastService();
        for (var i = 0; i < 5; i++) service.Add(i.ToString(), Severity.Info);
        Assert.Equal(4, service.Messages.Count);
        Assert.Equal("1", service.Messages[0].Message);
        var id = service.Messages[0].Id;
        service.Dismiss(id);
        service.Dismiss(id);
        Assert.Equal(3, service.Messages.Count);
    }
}
