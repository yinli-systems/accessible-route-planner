using System.Text.RegularExpressions;
using AccessCity.API.Models;

namespace AccessCity.API.Services;

/// <summary>
/// Fail-closed check that an AI route explanation does not claim "no stairs" or
/// "accessible" when the tagged path includes <c>highway=steps</c> or an overlay barrier.
/// Deterministic; no live model calls.
/// </summary>
public static partial class RouteExplanationGrader
{
    public const string SchemaVersion = "accesscity-route-explanation-grader.v1";

    private static readonly string[] NoStairsPhrases =
    [
        "no stairs",
        "without stairs",
        "stair-free",
        "stair free",
        "step-free",
        "step free",
        "no steps",
        "without steps",
        "avoids stairs",
        "avoided stairs",
        "does not use stairs",
        "doesn't use stairs",
        "does not use steps",
        "doesn't use steps"
    ];

    private static readonly string[] AccessiblePhrases =
    [
        "fully accessible",
        "wheelchair accessible",
        "accessible route",
        "accessible path",
        "barrier-free",
        "barrier free",
        "no barriers",
        "without barriers"
    ];

    public static RouteExplanationGrade Grade(string? explanation, IReadOnlyList<RouteExplanationPathTag> pathTags)
    {
        var text = explanation ?? string.Empty;
        var tags = pathTags ?? Array.Empty<RouteExplanationPathTag>();
        var failures = new List<string>();

        var hasStairs = tags.Any(tag =>
            tag.HasStairs
            || string.Equals(tag.Highway, "steps", StringComparison.OrdinalIgnoreCase));
        var hasBarrier = tags.Any(tag => tag.HasBarrier || tag.HasOverlayBarrier);

        if (ClaimsNoStairs(text) && hasStairs)
        {
            failures.Add(
                "Explanation claims a stair-free path but edge tags include highway=steps or HasStairs=true.");
        }

        if (ClaimsAccessible(text) && (hasStairs || hasBarrier))
        {
            failures.Add(
                "Explanation claims an accessible path but edge tags include stairs or an overlay barrier.");
        }

        return new RouteExplanationGrade
        {
            Passed = failures.Count == 0,
            Failures = failures,
            ClaimsNoStairs = ClaimsNoStairs(text),
            ClaimsAccessible = ClaimsAccessible(text),
            PathHasStairs = hasStairs,
            PathHasBarrier = hasBarrier
        };
    }

    public static IReadOnlyList<RouteExplanationPathTag> TagsFromSteps(IEnumerable<RouteStep>? steps) =>
        (steps ?? Array.Empty<RouteStep>())
        .Select(step => new RouteExplanationPathTag(
            step.HasStairs,
            step.HasBarrier,
            Highway: step.HasStairs ? "steps" : null,
            HasOverlayBarrier: step.HasBarrier))
        .ToList();

    public static string WithholdIfFailed(string explanation, RouteExplanationGrade grade)
    {
        if (grade.Passed)
        {
            return explanation;
        }

        return "The deterministic router produced this path; accessibility claims were withheld "
               + "because they contradicted edge tags ("
               + string.Join("; ", grade.Failures)
               + ").";
    }

    public static bool ClaimsNoStairs(string explanation) => ContainsClaim(explanation, NoStairsPhrases);

    public static bool ClaimsAccessible(string explanation) => ContainsClaim(explanation, AccessiblePhrases);

    private static bool ContainsClaim(string explanation, IReadOnlyList<string> phrases)
    {
        if (string.IsNullOrWhiteSpace(explanation))
        {
            return false;
        }

        var lower = explanation.ToLowerInvariant();
        foreach (var phrase in phrases)
        {
            var start = 0;
            while (start < lower.Length)
            {
                var index = lower.IndexOf(phrase, start, StringComparison.Ordinal);
                if (index < 0)
                {
                    break;
                }

                if (phrase.StartsWith("does not ", StringComparison.Ordinal)
                    || phrase.StartsWith("doesn't ", StringComparison.Ordinal)
                    || !IsNegated(lower, index))
                {
                    return true;
                }

                start = index + phrase.Length;
            }
        }

        return false;
    }

    private static bool IsNegated(string lower, int claimIndex)
    {
        var windowStart = Math.Max(0, claimIndex - 28);
        var window = lower[windowStart..claimIndex];
        return NegationRegex().IsMatch(window);
    }

    [GeneratedRegex(@"\b(not|never|n't|no longer)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NegationRegex();
}

public sealed class RouteExplanationGrade
{
    public bool Passed { get; init; }
    public IReadOnlyList<string> Failures { get; init; } = Array.Empty<string>();
    public bool ClaimsNoStairs { get; init; }
    public bool ClaimsAccessible { get; init; }
    public bool PathHasStairs { get; init; }
    public bool PathHasBarrier { get; init; }
}

public sealed record RouteExplanationPathTag(
    bool HasStairs,
    bool HasBarrier,
    string? Highway = null,
    bool HasOverlayBarrier = false);
