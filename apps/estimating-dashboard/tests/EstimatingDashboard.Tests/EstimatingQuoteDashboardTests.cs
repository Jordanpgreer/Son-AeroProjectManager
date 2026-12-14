using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Tests;

public sealed partial class EstimatingQuoteWorkflowServiceTests
{
    private static readonly DateTimeOffset DashboardNow = new(2026, 11, 19, 18, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Dashboard_period_is_inclusive_rfq_due_date_and_all_time_keeps_undated_records()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var first = DashboardQuote(2001, new(2026, 11, 1));
        var last = DashboardQuote(2002, new(2026, 11, 30, 23, 59, 59));
        var earlier = DashboardQuote(2003, new(2026, 10, 31));
        var later = DashboardQuote(2004, new(2026, 12, 1));
        var undated = DashboardQuote(2005, null);
        first.DateToEstimating = new(2026, 10, 1);
        last.EstimatingDueDateOverride = new(2026, 12, 5);
        fixture.Db.AddRange(first, last, earlier, later, undated);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var month = await Dashboard(fixture, from: "2026-11-01", to: "2026-11-30");
        Assert.Equal(new[] { 2001, 2002 }, month.Records.Select(row => row.QuoteNumber));
        Assert.Equal(2, month.Stats.ActiveCount);
        Assert.Equal(5, (await Dashboard(fixture)).Total);
        Assert.Equal(3, (await Dashboard(fixture, from: "2026-11-01")).Total);
        Assert.Equal(3, (await Dashboard(fixture, to: "2026-11-30")).Total);
        Assert.Empty(fixture.Db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Dashboard_mine_uses_global_unambiguous_identity_even_when_conflicting_name_is_outside_period()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        fixture.Db.AddRange(DashboardQuote(2010, new(2026, 11, 5), "Casey Lee"),
            DashboardQuote(2011, new(2026, 10, 5), "Casey Jones"),
            DashboardQuote(2012, new(2026, 11, 5), "Morgan"));
        await fixture.Db.SaveChangesAsync();
        var ambiguous = Editor("Casey") with { AccountName = "SONAERO\\clee" };
        Assert.Empty((await Dashboard(fixture, ambiguous, from: "2026-11-01", to: "2026-11-30")).Records);
        var performance = await fixture.Service.GetPerformanceAsync(ambiguous, "mine", null, default, month: "2026-11");
        Assert.Equal(0, performance.Stats.ActiveCount);
        var exact = await Dashboard(fixture, Editor("Casey Lee"), from: "2026-11-01", to: "2026-11-30");
        Assert.Equal(2010, Assert.Single(exact.Records).QuoteNumber);
        Assert.Equal(2, (await Dashboard(fixture, ambiguous, scope: "all", from: "2026-11-01", to: "2026-11-30")).Total);
    }

    [Fact]
    public async Task Performance_uses_all_time_cohorts_and_combines_case_variants_without_placeholder_assignments()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var mine = DashboardQuote(2013, new(2026, 11, 18));
        var dated = DashboardQuote(2014, new(2025, 4, 10), "Morgan");
        dated.IsCompleted = true;
        dated.EstimatingCompletionDate = new(2025, 4, 9);
        dated.QuoteStatus = "Won";
        dated.TotalValue = 250m;
        var undated = DashboardQuote(2015, null, " morgan ");
        var unassigned = DashboardQuote(2016, new(2026, 11, 18), "Unassigned");
        var sales = DashboardQuote(2017, null, "Sales");
        fixture.Db.AddRange(mine, dated, undated, unassigned, sales);
        await fixture.Db.SaveChangesAsync();

        var access = Editor("Casey Lee");
        var ownPerformance = await fixture.Service.GetPerformanceAsync(access, null, null, default);
        Assert.Equal(1, ownPerformance.Stats.ActiveCount);
        Assert.Equal(0, ownPerformance.Stats.MissingCompletionDateCount);
        Assert.Equal(new[] { "CASEY LEE", "MORGAN" }, ownPerformance.Estimators.Select(option => option.Id));
        Assert.Equal("Morgan", ownPerformance.Estimators[1].Name);

        var morgan = await fixture.Service.GetPerformanceAsync(access, "all", "MORGAN", default);
        Assert.Equal(1, morgan.Stats.ActiveCount);
        Assert.Equal(0, morgan.Stats.OverdueCount);
        Assert.Equal(1, morgan.Stats.CompletedCount);
        Assert.Equal(1, morgan.Stats.WonCount);
        Assert.Equal(250m, morgan.Stats.WonTotalValue);
        Assert.Equal(100m, morgan.Stats.OnTimePercentage);

        var all = await fixture.Service.GetPerformanceAsync(access, "all", null, default);
        Assert.Equal(2, all.Stats.ActiveCount);
        Assert.Equal(1, all.Stats.OverdueCount);
        Assert.Equal(1, all.Stats.CompletedCount);
        Assert.Equal(100m, all.Stats.OnTimePercentage);
    }

    [Fact]
    public async Task Performance_attributes_completions_and_outcomes_to_their_event_months_and_workload_to_today()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var won = DashboardQuote(2018, new(2026, 1, 30));
        won.DateToEstimating = new(2026, 1, 29);
        won.EstimatingCompletionDate = new(2026, 2, 2);
        won.IsCompleted = true;
        won.QuoteStatus = "Won";
        won.OutcomeDate = new(2026, 3, 10);
        won.TotalValue = 250m;
        var lost = DashboardQuote(2019, null);
        lost.IsCompleted = true;
        lost.EstimatingCompletionDate = new(2026, 1, 31);
        lost.QuoteStatus = "Lost";
        lost.OutcomeDate = new(2026, 3, 31);
        lost.TotalValue = 750m;
        var undated = DashboardQuote(2020, new(2026, 2, 13));
        undated.IsCompleted = true;
        undated.QuoteStatus = "Lost";
        var overdue = DashboardQuote(2021, new(2026, 9, 1));
        var active = DashboardQuote(2022, new(2026, 12, 1));
        fixture.Db.AddRange(won, lost, undated, overdue, active, DashboardQuote(2023, null, "Morgan"));
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var access = Editor("Casey Lee");
        Task<EstimatingQuotePerformanceDto> Period(string? month) =>
            fixture.Service.GetPerformanceAsync(access, "mine", null, default, month);
        var january = await Period("2026-01");
        var february = await Period("2026-02");
        var march = await Period("2026-03");
        var allTime = await Period(null);
        foreach (var result in new[] { january, february, march, allTime })
        {
            Assert.Equal(2, result.Stats.ActiveCount);
            Assert.Equal(1, result.Stats.OverdueCount);
            Assert.Equal(1, result.Stats.MissingCompletionDateCount);
            Assert.Equal(1, result.Stats.MissingOutcomeDateCount);
            Assert.Equal(new[] { "CASEY LEE", "MORGAN" }, result.Estimators.Select(option => option.Id));
        }
        Assert.Equal(1, january.Stats.CompletedCount);
        Assert.Equal(1, january.Stats.OnTimeMissingCount);
        Assert.Null(january.Stats.OnTimePercentage);
        Assert.Equal(1, february.Stats.CompletedCount);
        Assert.Equal(3m, february.Stats.AverageCompletionWorkdays);
        Assert.Equal(1, february.Stats.OnTimeSampleSize);
        Assert.Equal(0m, february.Stats.OnTimePercentage);
        Assert.Equal(0, january.Stats.WonCount + january.Stats.LostCount + february.Stats.WonCount + february.Stats.LostCount);
        Assert.Equal(0, march.Stats.CompletedCount);
        Assert.Equal((1, 1, 250m, 750m), (march.Stats.WonCount, march.Stats.LostCount,
            march.Stats.WonTotalValue, march.Stats.LostTotalValue));
        Assert.Equal((3, 1, 2), (allTime.Stats.CompletedCount, allTime.Stats.WonCount, allTime.Stats.LostCount));

        var team = await fixture.Service.GetPerformanceAsync(access, "all", null, default, "2026-02");
        Assert.Equal(3, team.Stats.ActiveCount);
        var morgan = await fixture.Service.GetPerformanceAsync(access, "all", "MORGAN", default, "2026-02");
        Assert.Equal(1, morgan.Stats.ActiveCount);
        Assert.Equal(0, morgan.Stats.CompletedCount);
        Assert.Equal(0, morgan.Stats.MissingCompletionDateCount);
        Assert.Empty(fixture.Db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Performance_averages_verified_durations_for_the_selected_estimator_and_completion_month()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var dated = DashboardQuote(2025, new(2026, 10, 19));
        dated.DateToEstimating = new(2026, 10, 9);
        dated.EstimatingCompletionDate = new(2026, 10, 12);
        var audited = DashboardQuote(2026, new(2026, 10, 20));
        AddSourceAudit(audited, EstimatingQuoteAuditFields.AssignmentDate, null, "2026-10-08", DashboardNow.AddDays(-1));
        AddSourceAudit(audited, EstimatingQuoteAuditFields.CompletionDate, null, "2026-10-12", DashboardNow.AddDays(-1));
        var missing = DashboardQuote(2027, new(2026, 10, 21));
        var invalid = DashboardQuote(2028, new(2026, 10, 22));
        invalid.DateToEstimating = new(2026, 10, 21);
        invalid.EstimatingCompletionDate = new(2026, 10, 20);
        invalid.Workdays = 15;
        var otherMonth = DashboardQuote(2029, new(2026, 11, 12));
        otherMonth.DateToEstimating = new(2026, 10, 19);
        otherMonth.EstimatingCompletionDate = new(2026, 10, 29);
        var otherEstimator = DashboardQuote(2031, new(2026, 10, 27), "Morgan");
        otherEstimator.Workdays = 10;
        var records = new[] { dated, audited, missing, invalid, otherMonth, otherEstimator };
        foreach (var record in records) record.IsCompleted = true;
        fixture.Db.AddRange(records);
        await fixture.Db.SaveChangesAsync();

        var result = await fixture.Service.GetPerformanceAsync(Editor("Casey Lee"), "mine", null, default, month: "2026-10");
        Assert.Equal(4.7m, result.Stats.AverageCompletionWorkdays);
        Assert.Equal(3, result.Stats.CompletionSampleSize);
        Assert.Equal(1, result.Stats.MissingCompletionDateCount);
        Assert.Equal(4, result.Stats.CompletedCount);

        var empty = await fixture.Service.GetPerformanceAsync(Editor("Casey Lee"), "mine", null, default, month: "2026-09");
        Assert.Null(empty.Stats.AverageCompletionWorkdays);
        Assert.Equal(0, empty.Stats.CompletionSampleSize);
    }

    [Fact]
    public async Task New_part_quote_stays_on_unassigned_dashboard_across_pulls_before_it_has_a_part_number()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var importer = new EstimatingHistoryImportService(fixture.Db, new());
        var quote = EstimatingHistoryImportService.CreateRow(1, "new-part-4427", 4427, "QUOTING", null,
            "Carlos", "Draft", null, "Unassigned", 0, null, null, null, null, null, 0, null, null,
            fulcrumQuoteItemsJson: "[]", fulcrumOpWarningsJson: "[]",
            fulcrumInspectionUpdatedAt: DashboardNow, updateFulcrumInspection: true);

        await importer.ApplyAutomatedAsync([quote], "Fulcrum", "sync", default);
        var first = Assert.Single((await Dashboard(fixture, scope: "unassigned", search: "#4427")).Records);
        await importer.ApplyAutomatedAsync([quote], "Fulcrum", "sync", default);
        var next = Assert.Single((await Dashboard(fixture, scope: "unassigned", search: "#4427")).Records);
        Assert.Equal(first.Id, next.Id);
        Assert.Equal("[]", (await fixture.Db.QuoteHistory.AsNoTracking().SingleAsync(q => q.Id == next.Id)).FulcrumQuoteItemsJson);
    }

    [Fact]
    public async Task Dashboard_unassigned_returns_missing_and_placeholder_assignments_and_tracks_reassignment()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var blank = DashboardQuote(2101, null, "   ");
        var placeholder = DashboardQuote(2102, null, " UNassigned ");
        placeholder.IsCompleted = true;
        fixture.Db.AddRange(blank, placeholder, DashboardQuote(2103, null, "Sales"), DashboardQuote(2104, null, "Morgan"));
        await fixture.Db.SaveChangesAsync();

        var page = await Dashboard(fixture, scope: "unassigned", page: 2, pageSize: 1);
        Assert.Equal(2, page.Total);
        Assert.Equal(1, page.Stats.ActiveCount);
        Assert.Equal(1, page.Stats.CompletedCount);
        Assert.Equal(placeholder.Id, Assert.Single(page.Records).Id);
        var active = await Dashboard(fixture, scope: "unassigned", status: "active", search: "#2101");
        var row = Assert.Single(active.Records);
        Assert.Equal(blank.Id, row.Id);
        Assert.False(row.CanGenerateEstimate);
        Assert.False(row.CanOpenQuoteStatus);

        blank.EstimatingRep = "Morgan";
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(placeholder.Id, Assert.Single((await Dashboard(fixture, scope: "unassigned")).Records).Id);
    }

    [Fact]
    public async Task Dashboard_estimator_filter_composes_with_table_filters_and_keeps_existing_row_access()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var first = DashboardQuote(2090, new(2026, 11, 10), "Morgan");
        var alias = DashboardQuote(2091, new(2026, 11, 12), " morgan ");
        var completed = DashboardQuote(2092, new(2026, 11, 12), "Morgan");
        var sameFirstName = DashboardQuote(2093, new(2026, 11, 12), "Morgan Chen");
        var otherDate = DashboardQuote(2094, new(2026, 10, 30), "Morgan");
        var otherSearch = DashboardQuote(2095, new(2026, 11, 11), "Morgan");
        var own = DashboardQuote(2096, new(2026, 11, 15));
        var former = DashboardQuote(2097, null, "Riley");
        var unassigned = DashboardQuote(2098, new(2026, 11, 17), "Unassigned");
        foreach (var record in new[] { first, alias, completed, sameFirstName, otherDate, own })
            record.Customer = "Shared Works";
        completed.IsCompleted = true;
        alias.ArdaStatusNotes = "Private notes";
        fixture.Db.AddRange(first, alias, completed, sameFirstName, otherDate, otherSearch, own, former, unassigned);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var access = Editor("Casey Lee");
        var result = await Dashboard(fixture, access, scope: "all", estimator: " morgan ",
            from: "2026-11-01", to: "2026-11-30", search: "shared", status: "active", page: 2, pageSize: 1);
        Assert.Equal(2, result.Total);
        Assert.Equal(2, result.Page);
        Assert.Equal(1, result.PageSize);
        Assert.Equal(3, result.Stats.ActiveCount);
        Assert.Equal(1, result.Stats.CompletedCount);
        var row = Assert.Single(result.Records);
        Assert.Equal(alias.Id, row.Id);
        Assert.Null(row.ArdaStatusNotes);
        Assert.False(row.CanOpenQuoteStatus);
        Assert.False(row.CanGenerateEstimate);

        var manager = access with { Role = EstimatingRoles.Admin };
        var managed = await Dashboard(fixture, manager, scope: "all", estimator: "MORGAN", search: "#2091");
        var managerRow = Assert.Single(managed.Records);
        Assert.Equal("Private notes", managerRow.ArdaStatusNotes);
        Assert.True(managerRow.CanOpenQuoteStatus);
        Assert.False(managerRow.CanGenerateEstimate);

        Assert.Equal(new[] { "CASEY LEE", "MORGAN", "MORGAN CHEN", "RILEY" },
            result.Estimators.Select(option => option.Id));
        var performance = await fixture.Service.GetPerformanceAsync(access, "all", null, default);
        Assert.Equal(performance.Estimators, result.Estimators);
        Assert.Contains((await Dashboard(fixture, access, scope: "all")).Records, record => record.Id == unassigned.Id);
        var restricted = access with { GrantedPermissions = [EstimatingPermissions.QuotesView] };
        Assert.Empty((await Dashboard(fixture, restricted)).Estimators);
        Assert.Empty(fixture.Db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Dashboard_all_metadata_redacts_other_workflow_notes_and_returns_exact_action_capabilities()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var own = DashboardQuote(2020, new(2026, 11, 20));
        var other = DashboardQuote(2021, new(2026, 11, 20), "Morgan");
        own.ArdaStatusNotes = "OWN-NOTES";
        other.ArdaStatusNotes = "PRIVATE-OTHER-NOTES";
        other.ArdaStatusChangedBy = "SONAERO\\restricted-actor";
        fixture.Db.AddRange(own, other);
        await fixture.Db.SaveChangesAsync();
        var editor = Editor("Casey Lee");

        var all = await Dashboard(fixture, editor, scope: "all");
        var ownRow = all.Records.Single(row => row.QuoteNumber == 2020);
        var otherRow = all.Records.Single(row => row.QuoteNumber == 2021);
        Assert.Equal("OWN-NOTES", ownRow.ArdaStatusNotes);
        Assert.True(ownRow.CanOpenQuoteStatus);
        Assert.True(ownRow.CanGenerateEstimate);
        Assert.Null(otherRow.ArdaStatusNotes);
        Assert.Null(otherRow.ArdaStatusChangedBy);
        Assert.False(otherRow.CanOpenQuoteStatus);
        Assert.False(otherRow.CanGenerateEstimate);
        Assert.DoesNotContain("PRIVATE-OTHER-NOTES", JsonSerializer.Serialize(all));
        Assert.DoesNotContain("restricted-actor", JsonSerializer.Serialize(all));

        var manager = editor with { Role = EstimatingRoles.Admin };
        var team = (await Dashboard(fixture, manager, scope: "all")).Records.Single(row => row.Id == other.Id);
        Assert.Equal("PRIVATE-OTHER-NOTES", team.ArdaStatusNotes);
        Assert.True(team.CanOpenQuoteStatus);
        Assert.False(team.CanGenerateEstimate);
        Assert.All((await Dashboard(fixture, editor with { IsPreview = true }, scope: "all")).Records,
            row => Assert.False(row.CanGenerateEstimate));
        var pageOnly = editor with { GrantedPermissions = [EstimatingPermissions.QuotesView] };
        var mine = Assert.Single((await Dashboard(fixture, pageOnly)).Records);
        Assert.False(mine.CanOpenQuoteStatus);
        Assert.False(mine.CanGenerateEstimate);
        var viewer = editor with { Role = EstimatingRoles.Viewer };
        Assert.False(Assert.Single((await Dashboard(fixture, viewer)).Records).CanGenerateEstimate);
    }

    [Theory]
    [InlineData("mine", false, false, false)]
    [InlineData("mine", true, true, false)]
    [InlineData("all", true, false, false)]
    [InlineData("all", true, false, true)]
    public async Task Dashboard_rejects_missing_scope_permissions_or_disabled_accounts(
        string scope, bool enabled, bool noQuotesPermission, bool manageOnly)
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var permissions = new List<string>();
        if (!noQuotesPermission) permissions.Add(EstimatingPermissions.QuotesView);
        if (manageOnly) permissions.Add(EstimatingPermissions.ManageHistory);
        var access = Editor("Casey Lee") with { IsEnabled = enabled, GrantedPermissions = permissions };
        await Assert.ThrowsAsync<EstimatingDashboard.Api.Services.EstimatingQuoteWorkflowForbiddenException>(() =>
            Dashboard(fixture, access, scope: scope));
    }

    [Fact]
    public async Task Dashboard_searches_imported_parts_customer_and_quote_number_without_changing_cohort_stats()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var one = DashboardQuote(2030, new(2026, 11, 20));
        one.Customer = "Aero Customer";
        one.FulcrumQuoteItemsJson = """[{"PartNumber":"PN-ABC"},{"partNumber":"pn-abc"},null,{"PartNumber":" "},{"PartNumber":42}]""";
        var two = DashboardQuote(2031, new(2026, 11, 21));
        two.FulcrumQuoteItemsJson = "not-json";
        var completed = DashboardQuote(2032, new(2026, 11, 16));
        completed.IsCompleted = true; completed.EstimatingCompletionDate = new(2026, 11, 16); completed.Workdays = 4;
        completed.QuoteStatus = "Won";
        fixture.Db.AddRange(one, two, completed);
        await fixture.Db.SaveChangesAsync();
        var baseline = await Dashboard(fixture);
        foreach (var search in new[] { "pn-aBc", "aero", "2030", "#2030" })
        {
            var result = await Dashboard(fixture, search: search, status: "active", pageSize: 1);
            Assert.Equal(2030, Assert.Single(result.Records).QuoteNumber);
            Assert.Equal(new[] { "PN-ABC" }, result.Records[0].PartNumbers);
            Assert.Equal(1, result.Total);
            Assert.Equal(baseline.Stats, result.Stats);
        }
        Assert.Empty((await Dashboard(fixture, search: "2031")).Records[0].PartNumbers);
        var paged = await Dashboard(fixture, page: 2, pageSize: 1);
        Assert.Equal(3, paged.Total);
        Assert.Equal(2031, Assert.Single(paged.Records).QuoteNumber);
        Assert.Equal(baseline.Stats, paged.Stats);
        Assert.Equal(baseline.Stats, (await Dashboard(fixture, status: "completed")).Stats);
    }

    [Fact]
    public async Task Dashboard_part_search_includes_later_imported_lines_without_stripping_part_number_hashes()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var quote = DashboardQuote(2033, new(2026, 11, 20));
        quote.FulcrumQuoteItemsJson = JsonSerializer.Serialize(Enumerable.Range(1, 250)
            .Select(number => new { PartNumber = "#PART-" + number }).ToArray());
        fixture.Db.Add(quote); await fixture.Db.SaveChangesAsync();
        var result = await Dashboard(fixture, search: "#PART-250");
        Assert.Equal(2033, Assert.Single(result.Records).QuoteNumber);
        Assert.Equal(250, result.Records[0].PartNumbers.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Dashboard_rejects_oversized_or_control_character_searches(bool control)
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        await Assert.ThrowsAsync<EstimatingDashboard.Api.Services.EstimatingQuoteWorkflowValidationException>(() =>
            Dashboard(fixture, search: control ? "part\nnumber" : new string('x', 201)));
    }

    [Fact]
    public async Task Dashboard_on_time_excludes_unverifiable_completion_and_uses_date_only_rfq_due()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var onDue = DashboardQuote(2040, new(2026, 11, 16, 1, 0, 0));
        onDue.EstimatingCompletionDate = new(2026, 11, 16, 23, 0, 0);
        var late = DashboardQuote(2041, new(2026, 11, 16)); late.EstimatingCompletionDate = new(2026, 11, 17);
        var missing = DashboardQuote(2042, new(2026, 11, 16));
        var future = DashboardQuote(2043, new(2026, 11, 16)); future.EstimatingCompletionDate = new(2026, 11, 20);
        var invalid = DashboardQuote(2044, new(2026, 11, 16)); invalid.EstimatingCompletionDate = DateTime.MinValue;
        var inverted = DashboardQuote(2045, new(2026, 11, 16));
        inverted.DateToEstimating = new(2026, 11, 18); inverted.EstimatingCompletionDate = new(2026, 11, 17);
        var noDue = DashboardQuote(2046, null); noDue.EstimatingCompletionDate = new(2026, 11, 16);
        var active = DashboardQuote(2047, new(2026, 11, 18));
        active.EstimatingCompletionDate = new(2026, 11, 17);
        foreach (var record in new[] { onDue, late, missing, future, invalid, inverted, noDue }) record.IsCompleted = true;
        fixture.Db.AddRange(onDue, late, missing, future, invalid, inverted, noDue, active);
        await fixture.Db.SaveChangesAsync();

        var result = await Dashboard(fixture);
        Assert.Equal(7, result.Stats.CompletedCount);
        Assert.Equal(1, result.Stats.OnTimeCount);
        Assert.Equal(3, result.Stats.OnTimeSampleSize);
        Assert.Equal(33.3m, result.Stats.OnTimePercentage);
        Assert.Equal(4, result.Stats.OnTimeMissingCount);
        Assert.Equal(1, result.Stats.ActiveCount);
        Assert.Equal(1, result.Stats.OverdueCount);
        Assert.All(result.Records.Where(row => row.IsCompleted), row => Assert.False(row.IsOverdue));
    }

    [Fact]
    public async Task Dashboard_on_time_uses_completion_and_rfq_dates_independently_of_invalid_assignment_duration()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var quote = DashboardQuote(2048, new(2026, 11, 17));
        quote.IsCompleted = true;
        quote.DateToEstimating = new(2026, 11, 18);
        quote.EstimatingCompletionDate = new(2026, 11, 17);
        fixture.Db.Add(quote); await fixture.Db.SaveChangesAsync();
        var stats = (await Dashboard(fixture)).Stats;
        Assert.Equal(1, stats.OnTimeCount);
        Assert.Equal(1, stats.OnTimeSampleSize);
        Assert.Equal(100m, stats.OnTimePercentage);
        Assert.Equal(0, stats.OnTimeMissingCount);
        Assert.Null(stats.AverageCompletionWorkdays);
        Assert.Equal(0, stats.CompletionSampleSize);
    }

    [Fact]
    public async Task Dashboard_overdue_is_customer_rfq_deadline_and_does_not_change_existing_personal_semantics()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var dueToday = DashboardQuote(2050, new(2026, 11, 19));
        dueToday.EstimatingDueDateOverride = new(2026, 11, 1);
        var rfqLate = DashboardQuote(2051, new(2026, 11, 18));
        rfqLate.EstimatingDueDateOverride = new(2026, 11, 30);
        fixture.Db.AddRange(dueToday, rfqLate);
        await fixture.Db.SaveChangesAsync();
        var late = await Dashboard(fixture, status: "overdue");
        Assert.Equal(2051, Assert.Single(late.Records).QuoteNumber);
        Assert.True(late.Records[0].IsOverdue);
        Assert.Equal(1, late.Stats.OverdueCount);
        var legacy = await fixture.Service.GetMineAsync(Editor("Casey Lee"), default);
        Assert.True(legacy.Single(row => row.QuoteNumber == 2050).IsOverdue);
        Assert.False(legacy.Single(row => row.QuoteNumber == 2051).IsOverdue);
    }

    [Fact]
    public async Task Dashboard_preserves_verified_average_audit_recovery_and_all_completed_coverage_rule()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var completed = DashboardQuote(2060, new(2026, 11, 18)); completed.IsCompleted = true;
        AddSourceAudit(completed, EstimatingQuoteAuditFields.AssignmentDate, null, "2026-11-12", DashboardNow.AddDays(-1));
        AddSourceAudit(completed, EstimatingQuoteAuditFields.CompletionDate, null, "2026-11-17", DashboardNow.AddDays(-1));
        fixture.Db.Add(completed); await fixture.Db.SaveChangesAsync();
        var stats = (await Dashboard(fixture)).Stats;
        Assert.Equal(4m, stats.AverageCompletionWorkdays);
        Assert.Equal(1, stats.CompletionSampleSize);
        Assert.Null(stats.OnTimePercentage);
        Assert.Equal(1, stats.OnTimeMissingCount);
        var unknown = DashboardQuote(2061, new(2026, 11, 18)); unknown.IsCompleted = true;
        fixture.Db.Add(unknown); await fixture.Db.SaveChangesAsync();
        var partial = (await Dashboard(fixture)).Stats;
        Assert.Null(partial.AverageCompletionWorkdays);
        Assert.Equal(1, partial.CompletionSampleSize);
        Assert.Equal(2, partial.CompletedCount);
    }

    [Fact]
    public async Task Dashboard_bounds_pagination_accepts_arda_status_and_empty_stats_are_unknown()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var quote = DashboardQuote(2070, new(2026, 11, 18)); quote.ArdaStatus = EstimatingArdaStatuses.InProgress;
        fixture.Db.Add(quote); await fixture.Db.SaveChangesAsync();
        var found = await Dashboard(fixture, status: "IN PROGRESS", page: -5, pageSize: 1000000);
        Assert.Single(found.Records); Assert.Equal(1, found.Page); Assert.Equal(100, found.PageSize);
        var beyond = await Dashboard(fixture, page: int.MaxValue, pageSize: int.MinValue);
        Assert.Empty(beyond.Records); Assert.Equal(1000000, beyond.Page); Assert.Equal(1, beyond.PageSize);
        var empty = await Dashboard(fixture, from: "2027-01-01");
        Assert.Equal(0, empty.Total); Assert.Null(empty.Stats.OnTimePercentage); Assert.Null(empty.Stats.AverageCompletionWorkdays);
    }

    [Theory]
    [InlineData("2026-2-01", null, null, null)]
    [InlineData("2026-11-20", "2026-11-01", null, null)]
    [InlineData("2026-02-30", null, null, null)]
    [InlineData(null, "2026-11-01T00:00:00", null, null)]
    [InlineData(null, null, "unknown", null)]
    [InlineData(null, null, null, "pending")]
    public async Task Dashboard_rejects_invalid_date_scope_or_status(string? from, string? to, string? scope, string? status)
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        await Assert.ThrowsAsync<EstimatingDashboard.Api.Services.EstimatingQuoteWorkflowValidationException>(() =>
            Dashboard(fixture, from: from, to: to, scope: scope, status: status));
    }

    private static EstimatingQuoteHistoryRecord DashboardQuote(int number, DateTime? due, string estimator = "Casey Lee")
    { var record = Quote(number, estimator); record.RfqDueDate = due; return record; }

    private static Task<EstimatingQuoteDashboardDto> Dashboard(Fixture fixture, EstimatingAccessProfile? access = null,
        string? scope = "mine", string? from = null, string? to = null, string? search = null, string? status = "all",
        int page = 1, int pageSize = 25, string? estimator = null) =>
        fixture.Service.GetDashboardAsync(access ?? Editor("Casey Lee"),
            scope, from, to, search, status, page, pageSize, default, estimator);
}
