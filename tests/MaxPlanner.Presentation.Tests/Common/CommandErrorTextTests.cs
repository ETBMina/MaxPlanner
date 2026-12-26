using AwesomeAssertions;
using MaxPlanner.Application.Common;
using MaxPlanner.Domain.Common;
using MaxPlanner.Presentation.Common.Services;
using MaxPlanner.Presentation.Tests.Testing;

namespace MaxPlanner.Presentation.Tests.Common;

/// <summary>T-06.7: a rule violation names the field the user knows, including custom fields, which have no fixed resource text.</summary>
[Trait("Req", "T-06")]
public sealed class CommandErrorTextTests
{
    private static readonly FakeStrings Strings = new FakeStrings()
        .With("Error_Required", "{0} is required.")
        .With("Error_Invalid", "{0} isn't valid.")
        .With("Field_Title", "Title")
        .With("Field_CustomFields", "Custom fields");

    [Fact]
    public void A_custom_field_error_names_the_fields_label()
    {
        var error = new ValidationFailedError(new DomainError(DomainErrorCodes.Required, "Custom:risk") { FieldLabel = "Risk level" });

        CommandErrorText.Describe(error, "Record_Task", Strings).Should().Be("Risk level is required.");
    }

    [Fact]
    public void A_custom_field_error_without_a_label_falls_back_to_custom_fields() =>
        CommandErrorText.Describe(new DomainError(DomainErrorCodes.UnknownField, "Custom:" + Guid.Empty), Strings).Should().Be("Custom fields isn't valid.");

    [Fact]
    public void A_built_in_field_error_uses_its_resource_text() =>
        CommandErrorText.Describe(new DomainError(DomainErrorCodes.Required, "Title"), Strings).Should().Be("Title is required.");
}
