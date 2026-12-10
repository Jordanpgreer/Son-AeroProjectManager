using ProjectTracker.Api.Dtos;
using ProjectTracker.Api.Models;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

public sealed class OperationDependencyPolicyTests
{
    [Fact]
    public void Delaying_only_the_start_keeps_the_operation_duration_across_non_working_days()
    {
        var operation = Task(1, 1, "Cut", "2026-12-09", "2026-12-10");
        operation.EstimatedDuration = 2;
        Project(operation);
        var proposed = Proposal(operation, "2026-12-10", "2026-12-10");

        var planned = OperationDependencyPolicy.ResolveEditedDates(
            operation, proposed, ScheduleCalendar.Default, new ScheduleCalculator());

        Assert.Equal(DateOnly.Parse("2026-12-14"), planned.EndDate);
        Assert.Equal(2, planned.EstimatedDuration);
    }

    [Fact]
    public void Delay_moves_branches_and_nested_dependents_on_the_work_calendar()
    {
        var source = Task(1, 1, "Cut", "2026-12-07", "2026-12-08");
        var locked = Task(2, 2, "Weld", "2026-12-10", "2026-12-14", source.Id);
        locked.StartDateLocked = true;
        locked.EstimatedDuration = 2;
        locked.OriginalStartDate = locked.StartDate;
        locked.PercentCompleteManual = false;
        var automatic = Task(3, 3, "Inspect", "2026-12-15", "2026-12-15");
        automatic.EstimatedDuration = 1;
        var branch = Task(4, 4, "Pack", "2026-12-09", "2026-12-10", source.Id);
        branch.EstimatedDuration = 2;
        var independent = Task(5, 5, "Independent", "2026-12-10", "2026-12-10");
        independent.StartDateLocked = true;
        var project = Project(source, locked, automatic, branch, independent);
        var proposed = Proposal(source, "2026-12-07", "2026-12-09");
        var calendar = ScheduleCalendar.Default with { Holidays = new HashSet<DateOnly> { DateOnly.Parse("2026-12-16") } };
        var calculator = new ScheduleCalculator();

        var delay = OperationDependencyPolicy.PlanDelay(project, source, proposed, calendar, calculator, new DateOnly(2026, 12, 7));

        Assert.NotNull(delay);
        Assert.Empty(OperationDependencyPolicy.FindDateConflicts(project, source, proposed, delay));
        Assert.Collection(delay.Shifts,
            shift => AssertShift(shift, locked, "2026-12-14", "2026-12-15"),
            shift => AssertShift(shift, automatic, "2026-12-17", "2026-12-17"),
            shift => AssertShift(shift, branch, "2026-12-10", "2026-12-14"));
        Assert.Equal(source.Id, locked.DependencyTaskId);
        Assert.Equal(DateOnly.Parse("2026-12-10"), locked.OriginalStartDate);
    }

    [Fact]
    public void Delay_flags_an_out_of_order_started_step_for_confirmation_without_moving_its_dates()
    {
        var source = Task(1, 1, "Cut", "2026-12-07", "2026-12-08");
        var future = Task(2, 2, "Weld", "2026-12-09", "2026-12-09", source.Id);
        var started = Task(3, 3, "Inspect", "2026-12-10", "2026-12-10", future.Id);
        started.ExternalActualStartDate = started.StartDate;
        var project = Project(source, future, started);
        var proposed = Proposal(source, "2026-12-07", "2026-12-09");

        var delay = OperationDependencyPolicy.PlanDelay(
            project, source, proposed, ScheduleCalendar.Default, new ScheduleCalculator(), new DateOnly(2026, 12, 10));

        Assert.NotNull(delay);
        AssertShift(Assert.Single(delay.Shifts), future, "2026-12-10", "2026-12-10");
        var conflict = Assert.Single(OperationDependencyPolicy.FindDateConflicts(project, source, proposed, delay));
        Assert.Same(started, conflict.Dependent);
        Assert.Same(future, conflict.Dependency);
        Assert.Equal(DateOnly.Parse("2026-12-10"), started.StartDate);
    }

    private static void AssertShift(OperationDateShift shift, ProjectTask operation, string start, string end)
    {
        Assert.Same(operation, shift.Operation);
        Assert.Equal(DateOnly.Parse(start), shift.StartDate);
        Assert.Equal(DateOnly.Parse(end), shift.EndDate);
    }

    [Fact]
    public void DetachDateConflicts_removes_the_edited_operations_blocking_dependency()
    {
        var dependency = Task(1, 1, "Cut", "2026-10-01", "2026-10-10");
        var operation = Task(2, 2, "Weld", "2026-10-11", "2026-10-12", dependency.Id);
        var project = Project(dependency, operation);
        var proposed = Proposal(operation, startDate: "2026-10-08", endDate: "2026-10-12");

        var conflicts = OperationDependencyPolicy.FindDateConflicts(project, operation, proposed);
        var effective = OperationDependencyPolicy.DetachDateConflicts(
            operation,
            proposed,
            conflicts,
            DateTimeOffset.Parse("2026-10-15T12:00:00Z"));

        var conflict = Assert.Single(conflicts);
        Assert.Same(operation, conflict.Dependent);
        Assert.Same(dependency, conflict.Dependency);
        Assert.Null(effective.DependencyTaskId);
        Assert.True(effective.StartDateLocked);
        Assert.Equal(dependency.Id, operation.DependencyTaskId);
    }

    [Fact]
    public void DetachDateConflicts_removes_only_downstream_links_blocked_by_the_new_end_date()
    {
        var operation = Task(1, 1, "Cut", "2026-10-01", "2026-10-03");
        var blocked = Task(2, 2, "Weld", "2026-10-05", "2026-10-06", operation.Id);
        var unaffected = Task(3, 3, "Inspect", "2026-10-20", "2026-10-21", operation.Id);
        var project = Project(operation, blocked, unaffected);
        var proposed = Proposal(operation, startDate: "2026-10-01", endDate: "2026-10-10");
        var now = DateTimeOffset.Parse("2026-10-15T12:00:00Z");

        var conflicts = OperationDependencyPolicy.FindDateConflicts(project, operation, proposed);
        OperationDependencyPolicy.DetachDateConflicts(operation, proposed, conflicts, now);

        var conflict = Assert.Single(conflicts);
        Assert.Same(blocked, conflict.Dependent);
        Assert.Null(blocked.DependencyTaskId);
        Assert.True(blocked.StartDateLocked);
        Assert.Equal(2, blocked.Version);
        Assert.Equal(now, blocked.UpdatedAt);
        Assert.Equal(operation.Id, unaffected.DependencyTaskId);
        Assert.False(unaffected.StartDateLocked);
        Assert.Equal(1, unaffected.Version);
    }

    [Fact]
    public void FindDateConflicts_allows_dates_that_remain_on_the_valid_side_of_dependencies()
    {
        var dependency = Task(1, 1, "Cut", "2026-10-01", "2026-10-03");
        var operation = Task(2, 2, "Weld", "2026-10-04", "2026-10-06", dependency.Id);
        var dependent = Task(3, 3, "Inspect", "2026-10-10", "2026-10-11", operation.Id);
        var project = Project(dependency, operation, dependent);
        var proposed = Proposal(operation, startDate: "2026-10-04", endDate: "2026-10-09");

        var conflicts = OperationDependencyPolicy.FindDateConflicts(project, operation, proposed);

        Assert.Empty(conflicts);
    }

    private static ProjectTask Task(
        int id,
        int sequence,
        string title,
        string startDate,
        string endDate,
        int? dependencyTaskId = null) => new()
        {
            Id = id,
            Sequence = sequence,
            Title = title,
            StartDate = DateOnly.Parse(startDate),
            EndDate = DateOnly.Parse(endDate),
            DependencyTaskId = dependencyTaskId
        };

    private static Project Project(params ProjectTask[] tasks)
    {
        var project = new Project { Id = 1, ProgramName = "Dependency policy test", Tasks = [.. tasks] };
        foreach (var task in tasks)
        {
            task.Project = project;
            task.ProjectId = project.Id;
        }
        return project;
    }

    private static TaskUpsertDto Proposal(ProjectTask task, string startDate, string endDate) => new(
        task.Sequence,
        task.ExternalTaskId,
        task.Title,
        task.Phase,
        task.WorkStation,
        task.DependencyTaskId,
        DateOnly.Parse(startDate),
        task.StartDateLocked,
        task.OriginalStartDate,
        DateOnly.Parse(endDate),
        task.OriginalEndDate,
        task.EstimatedDuration,
        task.ActualDuration,
        task.PercentComplete,
        task.PercentCompleteManual,
        task.Notes,
        [],
        task.Version,
        task.Project.Version);
}
