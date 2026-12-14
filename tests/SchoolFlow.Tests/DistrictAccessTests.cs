using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using SchoolFlow.Web.Services;
using Xunit;

namespace SchoolFlow.Tests;

/// <summary>Queue #119: "district" student access matches the roster whether it writes the code or the full name.</summary>
public class DistrictAccessTests
{
    private static StudentScopeService Scope(Dictionary<string, string?> settings) =>
        new(null!, null!, new MemoryCache(new MemoryCacheOptions()), new ConfigurationBuilder().AddInMemoryCollection(settings).Build());

    [Fact]
    public void FullNameMatch_KeepsTheCodeToo()
    {
        var scope = Scope(new()
        {
            ["Students:Match:Districts:BCTS"] = "Bergen County Technical Schools",
            ["Students:Match:Districts:BCSS"] = "Bergen County Special Services",
        });
        var names = scope.RosterDistricts("BCTS").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Contains("BCTS", names);
        Assert.Contains("Bergen County Technical Schools", names);
        Assert.DoesNotContain("BCSS", names);
        Assert.DoesNotContain("Bergen County Special Services", names);
        var filter = new StudentFilter(false, Array.Empty<string>(), names);
        Assert.True(filter.Allows(new SchoolFlow.Core.StudentInfo("1", "A", "B", "X", "9", "") { District = "BCTS" }));
        Assert.True(filter.Allows(new SchoolFlow.Core.StudentInfo("2", "A", "B", "X", "9", "") { District = "Bergen County Technical Schools" }));
        Assert.False(filter.Allows(new SchoolFlow.Core.StudentInfo("3", "A", "B", "X", "9", "") { District = "BCSS" }));
    }

    [Fact]
    public void NoMatch_UsesTheStaffValueAsItIs()
    {
        var names = Scope(new()).RosterDistricts(" BCSS ").Distinct().ToList();
        Assert.Equal(new[] { "BCSS" }, names);
        Assert.Empty(Scope(new()).RosterDistricts(""));
    }
}
