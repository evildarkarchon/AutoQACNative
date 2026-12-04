using AutoQACNative.Core.Updates;
using Shouldly;
using Xunit;

namespace AutoQACNative.Core.Tests.Updates;

public sealed class SemanticVersionTests
{
    [Theory]
    [InlineData("1.2.3", 1, 2, 3, null, null, false, "1.2.3")]
    [InlineData("v1.2.3", 1, 2, 3, null, null, false, "1.2.3")]
    [InlineData("V2.0.10", 2, 0, 10, null, null, false, "2.0.10")]
    [InlineData("1.0.0-beta.1", 1, 0, 0, "beta.1", null, true, "1.0.0-beta.1")]
    [InlineData("v1.0.0-rc.2+sha.5114f85", 1, 0, 0, "rc.2", "sha.5114f85", true, "1.0.0-rc.2")]
    [InlineData("1.2.3+20261203.1", 1, 2, 3, null, "20261203.1", false, "1.2.3")]
    [InlineData("  v0.9.1-alpha-1.0  ", 0, 9, 1, "alpha-1.0", null, true, "0.9.1-alpha-1.0")]
    public void TryParse_ValidSemVerStrings_ParsesComponentsAndNormalizes(
        string input,
        int expectedMajor,
        int expectedMinor,
        int expectedPatch,
        string? expectedPrerelease,
        string? expectedBuild,
        bool expectedIsPrerelease,
        string expectedNormalized)
    {
        var parsed = SemanticVersion.TryParse(input, out var version);

        parsed.ShouldBeTrue();
        version.Major.ShouldBe(expectedMajor);
        version.Minor.ShouldBe(expectedMinor);
        version.Patch.ShouldBe(expectedPatch);
        version.Prerelease.ShouldBe(expectedPrerelease);
        version.BuildMetadata.ShouldBe(expectedBuild);
        version.IsPrerelease.ShouldBe(expectedIsPrerelease);
        version.NormalizedString.ShouldBe(expectedNormalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("v1.2.x")]
    [InlineData("-1.0.0")]
    [InlineData("01.2.3")]
    [InlineData("1.02.3")]
    [InlineData("1.2.03")]
    [InlineData("1.2.3-")]
    [InlineData("1.2.3+")]
    [InlineData("1.2.3-alpha..1")]
    [InlineData("1.2.3-01")]
    [InlineData("1.2.3-beta!")]
    [InlineData("nightly")]
    public void TryParse_InvalidSemVerStrings_ReturnsFalse(string? input)
    {
        SemanticVersion.TryParse(input, out _).ShouldBeFalse();
    }

    [Fact]
    public void CompareTo_FollowsOfficialSemVer2PrecedenceOrder()
    {
        string[] ordered =
        [
            "1.0.0-alpha",
            "1.0.0-alpha.1",
            "1.0.0-alpha.beta",
            "1.0.0-beta",
            "1.0.0-beta.2",
            "1.0.0-beta.11",
            "1.0.0-rc.1",
            "1.0.0",
            "1.0.1-alpha.1",
            "1.0.1",
            "1.1.0-alpha.1",
            "1.1.0",
            "2.0.0-alpha.1",
            "2.0.0"
        ];

        var versions = ordered.Select(SemanticVersion.Parse).ToArray();

        for (var i = 0; i < versions.Length; i++)
        {
            versions[i].CompareTo(versions[i]).ShouldBe(0);
            for (var j = i + 1; j < versions.Length; j++)
            {
                (versions[i] < versions[j]).ShouldBeTrue($"Expected {versions[i]} < {versions[j]}");
                (versions[j] > versions[i]).ShouldBeTrue($"Expected {versions[j]} > {versions[i]}");
            }
        }
    }

    [Fact]
    public void CompareTo_AndEquality_IgnoreBuildMetadataAndLeadingV()
    {
        var a = SemanticVersion.Parse("v1.2.3-beta.1+sha.aaa111");
        var b = SemanticVersion.Parse("1.2.3-beta.1+sha.bbb222");
        var c = SemanticVersion.Parse("1.2.3-beta.1");

        a.CompareTo(b).ShouldBe(0);
        b.CompareTo(c).ShouldBe(0);
        a.ShouldBe(b);
        b.ShouldBe(c);
        a.GetHashCode().ShouldBe(c.GetHashCode());
    }

    [Fact]
    public void CompareTo_NumericIdentifierAlwaysPrecedesNonNumericIdentifier()
    {
        var numeric = SemanticVersion.Parse("1.0.0-999999999999999999999");
        var alphanumeric = SemanticVersion.Parse("1.0.0-a");

        (numeric < alphanumeric).ShouldBeTrue();
    }
}
