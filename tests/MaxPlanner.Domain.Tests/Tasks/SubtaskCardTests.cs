using AwesomeAssertions;
using MaxPlanner.Domain.Identifiers;
using MaxPlanner.Domain.Tasks;
using MaxPlanner.Domain.Values;
using static MaxPlanner.Domain.Tests.Fixtures;

namespace MaxPlanner.Domain.Tests.Tasks;

[Trait("Req", "B-16")]
[Trait("Req", "AC-32")]
public sealed class SubtaskCardTests
{
    [Fact]
    public void A_card_under_a_completed_task_gets_its_own_dates_and_leaves_the_parent_untouched()
    {
        var parent = UnlinkedTask(Completed);
        var card = SubtaskCard.Create(new SubtaskCardId(Guid.NewGuid()), parent.Id, SubtitleText.Create("Fix freeze copy").Value, null,
            Backlog, DateIntent.Unchanged, DateIntent.Unchanged, 1_024, Today, Now).Value;

        var started = card.MoveTo(Backlog, InProgress, 1_024, DateIntent.Unchanged, DateIntent.Unchanged, Today.AddDays(1), Now).Value;
        var done = started.MoveTo(InProgress, Completed, 1_024, DateIntent.Unchanged, DateIntent.Unchanged, Today.AddDays(2), Now).Value;

        done.Dates.Start.Should().Be(Today.AddDays(1));
        done.Dates.End.Should().Be(Today.AddDays(2));
        parent.StatusId.Should().Be(Completed.Id);
        parent.Dates.End.Should().Be(Today);
    }

    [Fact]
    [Trait("Req", "B-04")]
    public void Completing_a_card_again_replaces_its_end_date_and_leaves_the_parent_untouched()
    {
        var parent = UnlinkedTask(Completed);
        var card = SubtaskCard.Create(new SubtaskCardId(Guid.NewGuid()), parent.Id, SubtitleText.Create("Fix freeze copy").Value, null,
            Completed, DateIntent.Unchanged, DateIntent.Unchanged, 1_024, Today, Now).Value;

        var reopened = card.MoveTo(Completed, Backlog, 1_024, DateIntent.Unchanged, DateIntent.Unchanged, Today.AddDays(1), Now).Value;
        var redone = reopened.Update(card.Subtitle, null, Backlog, Completed, 1_024, DateIntent.Unchanged, DateIntent.Unchanged, Today.AddDays(4), Now).Value;
        var redoneWithDate = reopened.Update(card.Subtitle, null, Backlog, Completed, 1_024, DateIntent.Unchanged, DateIntent.Set(Today.AddDays(2)), Today.AddDays(4), Now).Value;

        reopened.Dates.End.Should().Be(Today);
        redone.Dates.End.Should().Be(Today.AddDays(4));
        redoneWithDate.Dates.End.Should().Be(Today.AddDays(2));
        parent.Dates.End.Should().Be(Today);
    }

    [Fact]
    [Trait("Req", "B-04")]
    public void Completing_a_card_from_the_backlog_sets_both_its_dates_so_it_can_be_reopened_later()
    {
        var parent = UnlinkedTask(Backlog);
        var card = SubtaskCard.Create(new SubtaskCardId(Guid.NewGuid()), parent.Id, SubtitleText.Create("Fix freeze copy").Value, null,
            Backlog, DateIntent.Unchanged, DateIntent.Unchanged, 1_024, Today, Now).Value;

        var done = card.MoveTo(Backlog, Completed, 1_024, DateIntent.Unchanged, DateIntent.Unchanged, Today, Now).Value;
        var reopened = done.MoveTo(Completed, InProgress, 1_024, DateIntent.Unchanged, DateIntent.Unchanged, Today.AddDays(1), Now).Value;

        (done.Dates.Start, done.Dates.End).Should().Be((Today, Today));
        reopened.Dates.Should().Be(done.Dates);
    }

    [Fact]
    public void A_card_requires_a_subtitle()
    {
        SubtitleText.Create("  ").IsSuccess.Should().BeFalse();
    }
}
