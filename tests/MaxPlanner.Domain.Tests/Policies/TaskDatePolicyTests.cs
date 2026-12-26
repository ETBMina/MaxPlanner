using AwesomeAssertions;
using MaxPlanner.Domain.Common;
using MaxPlanner.Domain.Policies;
using MaxPlanner.Domain.Values;
using static MaxPlanner.Domain.Tests.Fixtures;

namespace MaxPlanner.Domain.Tests.Policies;

[Trait("Req", "B-04")]
public sealed class TaskDatePolicyTests
{
    private static readonly DateOnly LastWeek = Today.AddDays(-7);

    [Fact]
    public void Creating_in_a_start_setting_status_stamps_today_as_start()
    {
        var dates = TaskDatePolicy.Apply(ActualDates.None, null, InProgress, DateIntent.Unchanged, DateIntent.Unchanged, Today).Value;

        dates.Start.Should().Be(Today);
        dates.End.Should().BeNull();
    }

    [Fact]
    public void Creating_in_a_completed_status_stamps_today_as_start_and_end()
    {
        TaskDatePolicy.Apply(ActualDates.None, null, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today)
            .Value.Should().Be(ActualDates.Create(Today, Today).Value);
    }

    [Fact]
    public void Completing_from_the_backlog_sets_both_dates_and_reopening_the_next_day_keeps_them()
    {
        // Owner decision, 2026-12-26.
        var done = TaskDatePolicy.Apply(ActualDates.None, Backlog, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today).Value;
        done.Should().Be(ActualDates.Create(Today, Today).Value);

        TaskDatePolicy.Apply(done, Completed, InProgress, DateIntent.Unchanged, DateIntent.Unchanged, Today.AddDays(1))
            .Value.Should().Be(done);
    }

    [Fact]
    public void A_start_date_cleared_in_the_same_command_stays_empty_when_completing()
    {
        TaskDatePolicy.Apply(ActualDates.None, Backlog, Completed, DateIntent.Cleared, DateIntent.Unchanged, Today)
            .Value.Should().Be(ActualDates.Create(null, Today).Value);
    }

    [Fact]
    public void Completing_with_an_earlier_end_date_starts_on_that_day_and_with_a_later_or_no_end_date_today()
    {
        Complete(DateIntent.Set(LastWeek)).Should().Be(ActualDates.Create(LastWeek, LastWeek).Value);
        Complete(DateIntent.Set(Today.AddDays(2))).Should().Be(ActualDates.Create(Today, Today.AddDays(2)).Value);
        Complete(DateIntent.Cleared).Should().Be(ActualDates.Create(Today, null).Value);

        static ActualDates Complete(DateIntent end) => TaskDatePolicy.Apply(ActualDates.None, Backlog, Completed, DateIntent.Unchanged, end, Today).Value;
    }

    [Fact]
    public void Editing_a_completed_record_without_a_start_date_fills_nothing()
    {
        var older = ActualDates.Create(null, LastWeek).Value;

        TaskDatePolicy.Apply(older, Completed, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today).Value.Should().Be(older);
    }

    [Fact]
    public void Reopening_a_record_completed_without_a_start_date_is_refused_with_its_own_error()
    {
        // Completed before the 2026-12-26 decision: only the end date was recorded.
        var older = ActualDates.Create(null, LastWeek).Value;

        var refused = TaskDatePolicy.Apply(older, Completed, InProgress, DateIntent.Unchanged, DateIntent.Unchanged, Today);

        refused.Error.Should().Be(new DomainError(DomainErrorCodes.StartDateAfterRecordedEnd, "EndDate"));
        TaskDatePolicy.Apply(older, Completed, InProgress, DateIntent.Unchanged, DateIntent.Cleared, Today).Value.Should().Be(ActualDates.Create(Today, null).Value);
        TaskDatePolicy.Apply(older, Completed, InProgress, DateIntent.Unchanged, DateIntent.Set(Today), Today).Value.Should().Be(ActualDates.Create(Today, Today).Value);
        TaskDatePolicy.Apply(older, Completed, Backlog, DateIntent.Unchanged, DateIntent.Unchanged, Today).Value.Should().Be(older, "the backlog sets no start date");
        TaskDatePolicy.Apply(older, Completed, InProgress, DateIntent.Unchanged, DateIntent.Unchanged, LastWeek).Value.Should().Be(ActualDates.Create(LastWeek, LastWeek).Value, "the same day is a valid range");
    }

    [Fact]
    public void Moving_into_a_start_setting_status_keeps_an_existing_start_date()
    {
        var existing = ActualDates.Create(LastWeek, null).Value;

        TaskDatePolicy.Apply(existing, Backlog, Developing, DateIntent.Unchanged, DateIntent.Unchanged, Today)
            .Value.Start.Should().Be(LastWeek);
    }

    [Fact]
    public void An_explicit_clear_in_the_same_command_wins_over_automation()
    {
        var dates = TaskDatePolicy.Apply(ActualDates.None, Backlog, InProgress, DateIntent.Cleared, DateIntent.Unchanged, Today).Value;

        dates.Start.Should().BeNull();
    }

    [Fact]
    public void An_explicitly_supplied_date_is_used_instead_of_today()
    {
        TaskDatePolicy.Apply(ActualDates.None, Backlog, InProgress, DateIntent.Set(LastWeek), DateIntent.Unchanged, Today)
            .Value.Start.Should().Be(LastWeek);
    }

    [Fact]
    public void Staying_in_the_same_status_is_not_a_transition_so_nothing_is_filled()
    {
        // A reorder within In Progress, or a rename of the status, must not backfill a cleared date.
        TaskDatePolicy.Apply(ActualDates.None, InProgress, InProgress, DateIntent.Unchanged, DateIntent.Unchanged, Today)
            .Value.Start.Should().BeNull();
    }

    [Fact]
    public void Reopening_a_completed_task_preserves_its_recorded_dates()
    {
        var done = ActualDates.Create(LastWeek, Today.AddDays(-1)).Value;

        var reopened = TaskDatePolicy.Apply(done, Completed, InProgress, DateIntent.Unchanged, DateIntent.Unchanged, Today).Value;

        reopened.Should().Be(done);
    }

    [Fact]
    public void Completing_again_replaces_an_earlier_end_date_with_today()
    {
        // Reopened after an earlier completion, then completed again: the new completion day wins.
        var reopened = ActualDates.Create(LastWeek, Today.AddDays(-3)).Value;

        var dates = TaskDatePolicy.Apply(reopened, InProgress, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today).Value;

        dates.Should().Be(ActualDates.Create(LastWeek, Today).Value);
    }

    [Fact]
    public void An_end_date_set_in_the_same_command_wins_over_completion()
    {
        var reopened = ActualDates.Create(LastWeek, Today.AddDays(-3)).Value;

        TaskDatePolicy.Apply(reopened, InProgress, Completed, DateIntent.Unchanged, DateIntent.Set(Today.AddDays(-1)), Today)
            .Value.End.Should().Be(Today.AddDays(-1));
    }

    [Fact]
    public void An_end_date_cleared_in_the_same_command_wins_over_completion()
    {
        var reopened = ActualDates.Create(LastWeek, Today.AddDays(-3)).Value;

        TaskDatePolicy.Apply(reopened, InProgress, Completed, DateIntent.Unchanged, DateIntent.Cleared, Today)
            .Value.End.Should().BeNull();
    }

    [Fact]
    public void An_edit_that_stays_completed_keeps_the_end_date()
    {
        // Same status (a label/flag edit or reorder) is not a transition, so the recorded End date stays.
        var done = ActualDates.Create(LastWeek, Today.AddDays(-3)).Value;

        TaskDatePolicy.Apply(done, Completed, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today)
            .Value.Should().Be(done);
    }

    [Fact]
    public void Moving_between_two_completed_statuses_is_a_transition_and_stamps_today()
    {
        var archived = Status("Closed", completed: true);
        var done = ActualDates.Create(LastWeek, Today.AddDays(-3)).Value;

        TaskDatePolicy.Apply(done, Completed, archived, DateIntent.Unchanged, DateIntent.Unchanged, Today)
            .Value.End.Should().Be(Today);
    }

    [Fact]
    public void Completing_keeps_an_existing_start_date()
    {
        var reopened = ActualDates.Create(LastWeek, Today.AddDays(-3)).Value;

        TaskDatePolicy.Apply(reopened, InProgress, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today)
            .Value.Start.Should().Be(LastWeek);
    }

    [Fact]
    public void Automation_that_would_invert_the_range_is_a_validation_error_not_a_silent_fix()
    {
        // The start is in the future; completing today would put End before Start.
        var futureStart = ActualDates.Create(Today.AddDays(3), null).Value;

        var result = TaskDatePolicy.Apply(futureStart, InProgress, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(DomainErrorCodes.DateRangeInverted);
    }

    [Fact]
    public void Replacing_an_end_date_that_would_invert_the_range_is_a_validation_error()
    {
        // Both dates in the future: re-completing today would put End before Start, so the move is refused.
        var future = ActualDates.Create(Today.AddDays(3), Today.AddDays(5)).Value;

        var result = TaskDatePolicy.Apply(future, InProgress, Completed, DateIntent.Unchanged, DateIntent.Unchanged, Today);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be(DomainErrorCodes.DateRangeInverted);
    }
}
