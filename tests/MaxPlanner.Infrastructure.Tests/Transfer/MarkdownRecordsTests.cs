using System.Text;
using AwesomeAssertions;
using MaxPlanner.Application.Transfer.External;
using MaxPlanner.Infrastructure.Transfer.External;

namespace MaxPlanner.Infrastructure.Tests.Transfer;

/// <summary>
/// B-13.3: checkboxes under a checklist heading become checklist items, and every other part of the body stays in the
/// notes, without repeating the imported checklist text.
/// </summary>
[Trait("Req", "B-13")]
public sealed class MarkdownRecordsTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Content_nested_under_a_checkbox_stays_in_the_notes(string lineBreak)
    {
        const string text = """
            ---
            title: One
            ---
            Intro

            ## Checklist
            - [ ] Parent
              wrapped line
              - plain bullet
              - [x] Child
                - child detail

              Extra paragraph
            - [x] Other

            ## Later
            Tail
            """;

        var row = Read(text.ReplaceLineEndings(lineBreak));

        row.Checklist.Should().Equal(
            new ExternalChecklistItem("Parent   wrapped line", false), new ExternalChecklistItem("Child", true), new ExternalChecklistItem("Other", true));
        row.Body!.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).Should().Equal(
            "Intro", "  - plain bullet", "    - child detail", "  Extra paragraph", "## Later", "Tail");
    }

    [Fact]
    public void Nested_content_that_starts_the_notes_keeps_its_indentation()
    {
        var row = Read("## Subtasks\n- [ ] Parent\n  - one\n  - two\n");

        row.Checklist.Should().Equal(new ExternalChecklistItem("Parent", false));
        row.Body.Should().Be("  - one\n  - two", "trimming only the first line would nest the second bullet under it");
    }

    [Fact]
    public void A_code_block_nested_under_a_checkbox_stays_in_the_notes_and_adds_no_items()
    {
        var row = Read("## Subtasks\n- [ ] Parent\n  ```\n  - [ ] not an item\n  ```\n");

        row.Checklist.Should().Equal(new ExternalChecklistItem("Parent", false));
        row.Body.Should().Be("  ```\n  - [ ] not an item\n  ```");
    }

    [Fact]
    public void Flat_checkboxes_leave_nothing_behind()
    {
        var row = Read("## Checklist\n- [ ] One\n- [x] Two\n  - [ ] Three\n");

        row.Checklist.Should().Equal(new ExternalChecklistItem("One", false), new ExternalChecklistItem("Two", true), new ExternalChecklistItem("Three", false));
        row.Body.Should().BeNull();
    }

    private ExternalRow Read(string text)
    {
        var path = _folder.Write("one.md", Encoding.UTF8.GetBytes(text));
        return MarkdownRecords.ReadFiles([path], _folder.Path, TestContext.Current.CancellationToken).Single().Rows.Single();
    }
}
