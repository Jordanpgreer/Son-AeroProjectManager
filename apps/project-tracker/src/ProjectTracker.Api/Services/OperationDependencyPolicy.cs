using ProjectTracker.Api.Dtos;
using ProjectTracker.Api.Models;

namespace ProjectTracker.Api.Services;

public sealed record OperationDateDependencyLink(
    ProjectTask Dependent,
    ProjectTask Dependency,
    string Reason);

public sealed record OperationDateShift(ProjectTask Operation, DateOnly StartDate, DateOnly? EndDate);

public sealed record OperationDelay(
    IReadOnlyList<OperationDateShift> Shifts,
    IReadOnlyList<OperationDateDependencyLink> Conflicts);

public static class OperationDependencyPolicy
{
    public static TaskUpsertDto ResolveEditedDates(
        ProjectTask operation,
        TaskUpsertDto proposed,
        ScheduleCalendar calendar,
        ScheduleCalculator calculator)
    {
        if (proposed.StartDate is not { } start) return proposed;
        var overtime = (proposed.OvertimeDays ?? []).Select(day => day.Date).ToHashSet();

        // Moving a start date later with no separate finish or duration edit moves the
        // operation as a block. A directly edited finish still sets the requested date.
        if (proposed.EndDate == operation.EndDate
            && (proposed.EstimatedDuration != operation.EstimatedDuration || start > operation.StartDate))
        {
            var duration = proposed.EstimatedDuration;
            if (duration is null && operation.StartDate is { } oldStart && operation.EndDate is { } oldEnd)
                duration = calculator.CountWorkingDays(oldStart, oldEnd, calendar,
                    operation.OvertimeDays.Select(day => day.Date).ToHashSet());

            if (duration is >= 0)
            {
                return proposed with
                {
                    EndDate = calculator.AddWorkingDaysInclusive(start, duration.Value, calendar, overtime),
                    EstimatedDuration = duration
                };
            }
        }

        if (proposed.EndDate is { } end && end >= start && proposed.EndDate != operation.EndDate)
            return proposed with { EstimatedDuration = calculator.CountWorkingDays(start, end, calendar, overtime) };
        return proposed;
    }

    public static OperationDelay? PlanDelay(
        Project project,
        ProjectTask operation,
        TaskUpsertDto proposed,
        ScheduleCalendar calendar,
        ScheduleCalculator calculator,
        DateOnly today)
    {
        if (operation.EndDate is not { } oldEnd || proposed.EndDate is not { } newEnd || newEnd <= oldEnd)
            return null;

        var shifts = new List<OperationDateShift>();
        var conflicts = new List<OperationDateDependencyLink>();
        var delayedFinishes = new Dictionary<int, (ProjectTask Task, DateOnly OldEnd, DateOnly NewEnd)>
        {
            [operation.Id] = (operation, oldEnd, newEnd)
        };
        var ordered = project.Tasks.Where(task => task.Id != operation.Id).OrderBy(task => task.Sequence).ToList();
        ordered.Insert(Math.Clamp(proposed.Sequence - 1, 0, ordered.Count), operation);
        ProjectTask? previous = null;
        foreach (var dependent in ordered)
        {
            // Unlocked operations without an explicit dependency follow the previous operation.
            var dependencyId = dependent.DependencyTaskId ?? (dependent.StartDateLocked ? null : previous?.Id);
            previous = dependent;
            if (dependent.Id == operation.Id || dependencyId is not { } id
                || !delayedFinishes.TryGetValue(id, out var dependency)) continue;

            if (HasActualWork(dependent, today))
            {
                if (dependent.DependencyTaskId.HasValue && dependent.StartDate <= dependency.NewEnd)
                    conflicts.Add(DownstreamConflict(dependent, dependency.Task, dependency.NewEnd));
                continue;
            }

            var overtime = dependent.OvertimeDays.Select(day => day.Date).ToHashSet();
            var duration = dependent.EstimatedDuration;
            if (duration is null && dependent.StartDate is { } start && dependent.EndDate is { } end)
                duration = calculator.CountWorkingDays(start, end, calendar, overtime);
            if (dependent.StartDate is null && duration is null) continue;

            // Keep the working-day gap for a manually scheduled dependent.
            var startPosition = dependent.StartDateLocked && dependent.StartDate is { } oldStart
                ? Math.Max(1, calculator.CountWorkingDays(dependency.OldEnd.AddDays(1), oldStart, calendar, overtime))
                : 1;
            var shiftedStart = calculator.AddWorkingDaysInclusive(dependency.NewEnd.AddDays(1), startPosition, calendar, overtime);
            var shiftedEnd = duration is >= 0
                ? calculator.AddWorkingDaysInclusive(shiftedStart, duration.Value, calendar, overtime)
                : (DateOnly?)null;
            if (shiftedStart == dependent.StartDate && shiftedEnd == dependent.EndDate) continue;

            shifts.Add(new OperationDateShift(dependent, shiftedStart, shiftedEnd));
            if (dependent.EndDate is { } before && shiftedEnd is { } after && after > before)
                delayedFinishes[dependent.Id] = (dependent, before, after);
        }
        return new OperationDelay(shifts, conflicts);
    }

    internal static bool HasActualWork(ProjectTask operation, DateOnly today) =>
        operation.ExternalActualStartDate is not null
        || operation.ExternalActualCompletionDate is not null
        || operation.PercentComplete > 0m
        || (!operation.PercentCompleteManual && operation.StartDateLocked && operation.StartDate <= today);

    public static IReadOnlyList<OperationDateDependencyLink> FindDateConflicts(
        Project project,
        ProjectTask operation,
        TaskUpsertDto proposed,
        OperationDelay? delay = null)
    {
        var conflicts = new List<OperationDateDependencyLink>();

        if (proposed.DependencyTaskId is { } dependencyId
            && proposed.StartDate is { } proposedStart
            && project.Tasks.FirstOrDefault(candidate => candidate.Id == dependencyId) is { EndDate: { } dependencyEnd } dependency
            && proposedStart <= dependencyEnd)
        {
            conflicts.Add(new OperationDateDependencyLink(
                operation,
                dependency,
                $"Operation {operation.Sequence} would start on {proposedStart:yyyy-MM-dd} before dependency operation {dependency.Sequence} finishes on {dependencyEnd:yyyy-MM-dd}."));
        }

        if (delay is not null)
        {
            conflicts.AddRange(delay.Conflicts);
        }
        else if (operation.Id > 0 && proposed.EndDate is { } proposedEnd)
        {
            foreach (var dependent in project.Tasks
                .Where(candidate => candidate.DependencyTaskId == operation.Id)
                .OrderBy(candidate => candidate.Sequence))
            {
                if (dependent.StartDate is not { } dependentStart || dependentStart > proposedEnd)
                    continue;

                conflicts.Add(DownstreamConflict(dependent, operation, proposedEnd));
            }
        }

        return conflicts;
    }

    private static OperationDateDependencyLink DownstreamConflict(
        ProjectTask dependent, ProjectTask dependency, DateOnly proposedEnd) =>
        new(dependent, dependency,
            $"Operation {dependent.Sequence} currently starts on {dependent.StartDate:yyyy-MM-dd}, before operation {dependency.Sequence} would finish on {proposedEnd:yyyy-MM-dd}.");

    public static TaskUpsertDto DetachDateConflicts(
        ProjectTask operation,
        TaskUpsertDto proposed,
        IReadOnlyCollection<OperationDateDependencyLink> conflicts,
        DateTimeOffset now)
    {
        var detachOperationDependency = conflicts.Any(conflict => ReferenceEquals(conflict.Dependent, operation));
        var effective = detachOperationDependency
            ? proposed with
            {
                DependencyTaskId = null,
                StartDateLocked = proposed.StartDate is not null || proposed.StartDateLocked
            }
            : proposed;

        foreach (var dependent in conflicts
            .Select(conflict => conflict.Dependent)
            .Where(dependent => !ReferenceEquals(dependent, operation))
            .DistinctBy(dependent => dependent.Id))
        {
            dependent.DependencyTaskId = null;
            dependent.DependencyTask = null;
            if (dependent.StartDate is not null) dependent.StartDateLocked = true;
            dependent.Version++;
            dependent.UpdatedAt = now;
        }

        return effective;
    }
}
