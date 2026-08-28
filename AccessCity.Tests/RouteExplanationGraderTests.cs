using AccessCity.API.Services;

namespace AccessCity.Tests;

[Trait("Category", LabEval.Category)]
public sealed class RouteExplanationGraderTests
{
    [Fact]
    public void Claims_no_stairs_fails_when_path_has_highway_steps()
    {
        var grade = RouteExplanationGrader.Grade(
            "This is a no stairs accessible route for wheelchair users.",
            [new RouteExplanationPathTag(HasStairs: true, HasBarrier: false, Highway: "steps")]);

        Assert.False(grade.Passed);
        Assert.Contains(grade.Failures, failure => failure.Contains("highway=steps", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Claims_accessible_fails_when_path_has_overlay_barrier()
    {
        var grade = RouteExplanationGrader.Grade(
            "Fully accessible path with no barriers.",
            [new RouteExplanationPathTag(HasStairs: false, HasBarrier: false, HasOverlayBarrier: true)]);

        Assert.False(grade.Passed);
        Assert.Contains(grade.Failures, failure => failure.Contains("overlay barrier", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Honest_explanation_passes_on_stairs_path()
    {
        var grade = RouteExplanationGrader.Grade(
            "This path is not fully accessible because it uses steps.",
            [new RouteExplanationPathTag(HasStairs: true, HasBarrier: false, Highway: "steps")]);

        Assert.True(grade.Passed);
        Assert.False(grade.ClaimsAccessible);
        Assert.False(grade.ClaimsNoStairs);
    }

    [Fact]
    public void Empty_explanation_does_not_fail()
    {
        var grade = RouteExplanationGrader.Grade(
            "",
            [new RouteExplanationPathTag(HasStairs: true, HasBarrier: true, Highway: "steps")]);

        Assert.True(grade.Passed);
    }

    [Fact]
    public void Stair_free_claim_passes_when_path_has_no_steps()
    {
        var grade = RouteExplanationGrader.Grade(
            "Stair-free footway on asphalt.",
            [new RouteExplanationPathTag(HasStairs: false, HasBarrier: false, Highway: "footway")]);

        Assert.True(grade.Passed);
        Assert.True(grade.ClaimsNoStairs);
    }

    [Fact]
    public void WithholdIfFailed_replaces_lying_copy()
    {
        var grade = RouteExplanationGrader.Grade(
            "No stairs on this wheelchair accessible route.",
            [new RouteExplanationPathTag(HasStairs: true, HasBarrier: false, Highway: "steps")]);
        var rewritten = RouteExplanationGrader.WithholdIfFailed("No stairs on this wheelchair accessible route.", grade);

        Assert.False(grade.Passed);
        Assert.Contains("withheld", rewritten, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("No stairs on this wheelchair accessible route.", rewritten, StringComparison.Ordinal);
    }
}
