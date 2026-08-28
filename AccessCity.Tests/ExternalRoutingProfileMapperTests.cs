using AccessCity.API.Services;
using AccessCity.API.Services.External;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class ExternalRoutingProfileMapperTests
{
    [Theory]
    [InlineData("standard")]
    [InlineData("manual-wheelchair")]
    [InlineData("power-wheelchair")]
    [InlineData("stroller")]
    [InlineData("walking")]
    [InlineData("Walking")]
    [InlineData(null)]
    public void ToOsrmProfileSlug_never_emits_walking(string? profile)
    {
        var slug = ExternalRoutingProfileMapper.ToOsrmProfileSlug(profile);
        Assert.False(ExternalRoutingProfileMapper.IsForbiddenOsrmSlug(slug));
        Assert.Equal(ExternalRoutingProfileMapper.OsrmPedestrianSlug, slug);
        Assert.NotEqual("walking", slug, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("http://osrm:5000/route/v1/walking/")]
    [InlineData("http://osrm:5000/route/v1/walking")]
    [InlineData("http://127.0.0.1:5000/route/v1/WALKING/")]
    public void EnsurePedestrianOsrmBaseUrl_rewrites_walking_to_foot(string walkingUrl)
    {
        var url = ExternalRoutingProfileMapper.EnsurePedestrianOsrmBaseUrl(walkingUrl);
        Assert.DoesNotContain("/walking", url, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/foot/", url, StringComparison.OrdinalIgnoreCase);
    }
}
