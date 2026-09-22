using AskDroid.Services;
using Xunit;

namespace AskDroid.Tests;

public class ConversationStateTests
{
    [Fact]
    public void Queue_PreservesImagesAndDrainsOneMessageAtATime()
    {
        var state = new ConversationState();
        var image = new AttachedImage([1, 2, 3], "image/png", "one.png");
        state.AddPending("steer", Array.Empty<AttachedImage>(), PendingDelivery.Steering);
        state.AddPending("first", [image], PendingDelivery.Queued);
        state.AddPending("second", Array.Empty<AttachedImage>(), PendingDelivery.Queued);

        var next = state.TakeNextQueued();

        Assert.NotNull(next);
        Assert.Equal("first", next!.Text);
        Assert.Same(image, Assert.Single(next.Images));
        Assert.Single(state.Pending);
        Assert.Equal("second", state.Pending[0].Text);
    }

    [Fact]
    public void RemovePending_RemovesOnlyTheRequestedMessage()
    {
        var state = new ConversationState();
        var first = state.AddPending("first", Array.Empty<AttachedImage>(), PendingDelivery.Queued);
        var second = state.AddPending("second", Array.Empty<AttachedImage>(), PendingDelivery.Queued);

        var removed = state.RemovePending(first.Id);

        Assert.True(removed);
        Assert.False(state.RemovePending(Guid.NewGuid()));
        Assert.Equal(second, Assert.Single(state.Pending));
    }

    [Fact]
    public void SessionBreak_IsInsertedBeforeFirstTurnAfterExpiry()
    {
        var state = new ConversationState();
        state.BeginTurn("first question", Array.Empty<AttachedImage>()).Status =
            ConversationTurnStatus.Completed;
        state.NeedsSessionBreak = true;

        state.BeginTurn("follow up", Array.Empty<AttachedImage>());

        Assert.Equal(3, state.Turns.Count);
        Assert.Equal(ConversationTurnStatus.SessionBreak, state.Turns[1].Status);
        Assert.Equal("follow up", state.Turns[2].Question);
    }

    [Fact]
    public void DerivedTitle_CollapsesWhitespaceAndLimitsLength()
    {
        var title = ConversationState.DerivedTitle(
            "  Explain   why persistent conversations need request correlation across turns  ");

        Assert.DoesNotContain("  ", title);
        Assert.True(title.Length <= 48);
        Assert.StartsWith("Explain why persistent", title);
    }
}
