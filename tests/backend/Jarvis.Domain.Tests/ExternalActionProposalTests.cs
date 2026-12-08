using Jarvis.Domain.Actions;
using Xunit;

namespace Jarvis.Domain.Tests;

public sealed class ExternalActionProposalTests
{
    [Fact]
    public void LifecycleTransitionsFromPendingToSucceededAndRejectsDoubleExecution()
    {
        var proposal = ExternalActionProposal.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "email.archive",
            "outlook",
            "Archive 2 emails",
            "{}",
            "turn-1",
            1_000);

        Assert.Equal(ExternalActionStatus.Pending, proposal.Status);
        Assert.True(proposal.MarkExecuting(2_000));
        Assert.Equal(ExternalActionStatus.Executing, proposal.Status);
        Assert.False(proposal.MarkExecuting(2_500));
        Assert.False(proposal.MarkRejected(2_600));

        Assert.True(proposal.MarkSucceeded("Done", 3_000));
        Assert.Equal(ExternalActionStatus.Succeeded, proposal.Status);
        Assert.Equal("Done", proposal.ResultSummary);
        Assert.False(proposal.MarkFailed("Oops", 3_500));
    }

    [Fact]
    public void PendingProposalCanBeRejected()
    {
        var proposal = ExternalActionProposal.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            null,
            "calendar.create_event",
            "gmail",
            "Create meeting",
            "{}",
            "turn-2",
            1_000);

        Assert.True(proposal.MarkRejected(2_000));
        Assert.Equal(ExternalActionStatus.Rejected, proposal.Status);
        Assert.False(proposal.MarkExecuting(3_000));
    }
}
