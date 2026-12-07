using System.Text.RegularExpressions;
using Inu.Core;

namespace Inu.Core.Tests;

public sealed partial class ProductInfoTests
{
    [Fact]
    public void Version_is_a_plain_semantic_version_without_a_commit_hash() =>
        Assert.Matches(SemVer(), ProductInfo.Version);

    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemVer();
}
