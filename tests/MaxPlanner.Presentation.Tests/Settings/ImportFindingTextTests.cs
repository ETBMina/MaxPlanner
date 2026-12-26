using System.Reflection;
using AwesomeAssertions;
using MaxPlanner.Application.Transfer;
using MaxPlanner.Presentation.Common.Services;

namespace MaxPlanner.Presentation.Tests.Settings;

/// <summary>The import preview builds these resource keys from finding codes and entity names, so a missing text would show the key.</summary>
[Trait("Req", "T-10")]
public sealed class ImportFindingTextTests
{
    public static TheoryData<string> Keys =>
    [
        .. Constants(typeof(ImportFindingCodes)).Select(c => "Import_Finding_" + c.Replace("-", string.Empty, StringComparison.Ordinal)),
        .. Constants(typeof(ImportEntity)).Select(e => "Transfer_Entity_" + e),
    ];

    [Theory]
    [MemberData(nameof(Keys))]
    public void Every_finding_code_and_entity_has_a_text(string key) => ResourceStrings.Shared.GetString(key).Should().NotBe(key);

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
}
