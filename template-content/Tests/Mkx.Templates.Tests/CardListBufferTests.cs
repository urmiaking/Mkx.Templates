using Mkx.Templates.Client.Components.UI;

namespace Mkx.Templates.Tests;

public sealed class CardListBufferTests
{
    [Fact]
    public void AppendsAndStopsAtTotal()
    {
        var buffer = new CardListBuffer<int>();
        Assert.True(buffer.HasMore);
        buffer.Apply(new([1, 2], 3));
        Assert.True(buffer.HasMore);
        buffer.Apply(new([3], 3));
        Assert.Equal(new[] { 1, 2, 3 }, buffer.Items);
        Assert.Equal(3, buffer.Offset);
        Assert.False(buffer.HasMore);
    }

    [Fact]
    public void FailureKeepsRecordsAndOffsetForRetry()
    {
        var buffer = new CardListBuffer<int>();
        buffer.Apply(new([1, 2], 4));
        buffer.Apply(new([], 0, "error"));
        Assert.Equal(new[] { 1, 2 }, buffer.Items);
        Assert.Equal(2, buffer.Offset);
        Assert.Equal(4, buffer.Total);
        Assert.Equal("error", buffer.Error);
        buffer.Apply(new([3, 4], 4));
        Assert.Null(buffer.Error);
        Assert.False(buffer.HasMore);
    }

    [Fact]
    public void EmptyBatchStopsAndResetClearsState()
    {
        var buffer = new CardListBuffer<int>();
        buffer.Apply(new([1, 2], 5));
        buffer.Apply(new([], 5));
        Assert.False(buffer.HasMore);
        Assert.Equal(2, buffer.Total);
        buffer.Reset();
        Assert.True(buffer.HasMore);
        Assert.False(buffer.HasLoaded);
        Assert.Empty(buffer.Items);
        Assert.Equal(0, buffer.Offset);
    }

    [Fact]
    public void DuplicateKeysDoNotDuplicateCardsOrStallOffset()
    {
        var buffer = new CardListBuffer<int>();
        buffer.Apply(new([1, 2], 4), x => x);
        buffer.Apply(new([2, 3], 4), x => x);
        Assert.Equal(new[] { 1, 2, 3 }, buffer.Items);
        Assert.Equal(4, buffer.Offset);
        Assert.False(buffer.HasMore);
    }

    [Fact]
    public void RefreshKeepsRecordsUntilSuccessAndReplacesKeysAndOffset()
    {
        var buffer = new CardListBuffer<int>();
        buffer.Apply(new([1, 2], 2), x => x);

        buffer.Apply(new([], 0, "error"), replace: true);
        Assert.Equal(new[] { 1, 2 }, buffer.Items);
        Assert.Equal(2, buffer.Offset);

        buffer.Apply(new([2], 1), x => x, replace: true);
        Assert.Equal(new[] { 2 }, buffer.Items);
        Assert.Equal(1, buffer.Offset);
        Assert.Null(buffer.Error);

        buffer.Apply(new([], 0), replace: true);
        Assert.True(buffer.HasLoaded);
        Assert.Empty(buffer.Items);
        Assert.False(buffer.HasMore);
    }
}
