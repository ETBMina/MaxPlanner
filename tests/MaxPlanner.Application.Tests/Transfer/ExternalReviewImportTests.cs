using AwesomeAssertions;
using MaxPlanner.Application.Abstractions;
using MaxPlanner.Application.Transfer;
using MaxPlanner.Application.Transfer.External;
using MaxPlanner.Domain.Identifiers;
using static MaxPlanner.Application.Tests.TestWorkspace;

namespace MaxPlanner.Application.Tests.Transfer;

/// <summary>B-13: review values that do not come from a mapped column of their own still reach the review.</summary>
[Trait("Req", "B-13")]
public sealed class ExternalReviewImportTests
{
    private const string TableName = "Markdown › Review";
    private static readonly DateTimeOffset Now = new(2026, 10, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_markdown_body_becomes_the_comments()
    {
        var review = PlanReview([("Title", ExternalField.Title, "Check freeze")], body: "Looks good\nShip it");

        (review.Content.Comments?.Value).Should().Be("Looks good\nShip it");
    }

    [Fact]
    public void A_completed_on_date_without_a_done_column_marks_the_review_done()
    {
        var review = PlanReview([("Title", ExternalField.Title, "Check freeze"), ("Completed", ExternalField.CompletedOn, "2026-10-20")]);

        (review.IsDone, review.CompletedOn).Should().Be((true, new DateOnly(2026, 10, 20)));
    }

    [Fact]
    public void A_merge_applies_the_body_and_the_completed_on_date_to_the_imported_review()
    {
        var ledger = new Dictionary<(string, string), Guid>();
        var first = PlanReview([("Title", ExternalField.Title, "Check freeze")], ledger: ledger);
        ledger[(ImportEntity.Review, "review.md")] = first.Id.Value;

        var merged = PlanReview([("Title", ExternalField.Title, "Check freeze"), ("Completed", ExternalField.CompletedOn, "2026-10-20")], "Done", ledger, first);

        merged.Id.Should().Be(first.Id);
        (merged.Content.Comments?.Value, merged.IsDone, merged.CompletedOn).Should().Be(("Done", true, new DateOnly(2026, 10, 20)));
    }

    [Fact]
    public void A_merge_without_a_body_or_a_completed_on_date_keeps_the_comments_and_the_done_state()
    {
        var ledger = new Dictionary<(string, string), Guid>();
        var first = PlanReview([("Title", ExternalField.Title, "Check freeze"), ("Completed", ExternalField.CompletedOn, "2026-10-20")], "Done", ledger);
        ledger[(ImportEntity.Review, "review.md")] = first.Id.Value;

        var merged = PlanReview([("Title", ExternalField.Title, "Renamed")], ledger: ledger, existing: first);

        (merged.Content.Title.Value, merged.Content.Comments?.Value, merged.IsDone).Should().Be(("Renamed", "Done", true));
    }

    private static Domain.Reviews.ReviewItem PlanReview(
        (string Column, ExternalField Field, string Value)[] cells,
        string? body = null,
        Dictionary<(string, string), Guid>? ledger = null,
        Domain.Reviews.ReviewItem? existing = null)
    {
        var table = new ExternalTable(TableName, ExternalSourceKind.Markdown, ExternalEntity.Review, [.. cells.Select(c => c.Column)],
            [new ExternalRow("review.md", 1, [.. cells.Select(c => new ExternalValue(c.Value))], null, body)]);
        var mode = existing is null ? ImportMode.CreateOnly : ImportMode.Merge;
        var options = new ExternalImportOptions
        {
            SourceNamespace = "test",
            Mode = mode,
            Tables = [new ExternalTableMapping(TableName, ExternalEntity.Review, [.. cells.Select(c => c.Field)])],
            NowUtc = Now,
        };
        var draft = ExternalImportPlanner.Build(new ExternalSource([table], []), options, SeedWorkflow, new Dictionary<string, Guid>(), ledger ?? []);
        var snapshot = new ReadSnapshot(0, [], [], [], [], existing is null ? [] : [existing], [], SeedWorkflow);

        var plan = ImportPlanner.Plan(draft.Document, snapshot, mode, new ImportContext(new HashSet<Guid>(), "test", draft.SourceKeys), Now);

        plan.Findings.Should().NotContain(f => f.Severity == ImportSeverity.Error);
        return plan.Reviews.Should().ContainSingle().Subject.Record;
    }
}
