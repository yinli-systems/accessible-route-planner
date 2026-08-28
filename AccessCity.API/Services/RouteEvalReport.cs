using System.Text.Json;
using System.Text.Json.Serialization;

namespace AccessCity.API.Services;

public sealed class RouteEvalReport
{
    public const string CurrentSchemaVersion = "accesscity-route-eval.v1";

    public string SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string GeneratedAtUtc { get; init; } = "";
    public string Generator { get; init; } = "lab-evals-smoke";
    public RouteEvalSplit Smoke { get; init; } = new();
    public RouteEvalSplit HoldoutLabeled { get; init; } = new();
    public List<RouteEvalFixtureProfileRow> ByFixtureProfile { get; init; } = [];
    public RouteEvalVisionGap Vision { get; init; } = new();
}

public sealed class RouteEvalSplit
{
    public int N { get; init; }
    public int Violating { get; init; }
    public double EdgeTagViolationRate { get; init; }
    public string Status { get; init; } = "run";
    public string? Note { get; init; }
}

public sealed class RouteEvalFixtureProfileRow
{
    public string Fixture { get; init; } = "";
    public string Profile { get; init; } = "";
    public int N { get; init; }
    public int Violating { get; init; }
    public double EdgeTagViolationRate { get; init; }
    public List<string> SampleViolations { get; init; } = [];
}

public sealed class RouteEvalVisionGap
{
    public RouteEvalUkShift UkShift { get; init; } = new();
}

public sealed class RouteEvalUkShift
{
    public string Region { get; init; } = "UK";
    public string Status { get; init; } = "missing";
    public double? F1 { get; init; }
    public string Note { get; init; } =
        "RampNet/Hugging Face UK-shift evaluation was not run. Do not invent F1.";
}

public sealed class RouteEvalCaseResult
{
    public string Name { get; init; } = "";
    public string Fixture { get; init; } = "";
    public string Profile { get; init; } = "";
    public bool Executed { get; init; }
    public bool IsSmoke { get; init; }
    public IReadOnlyList<string> EdgeTagViolations { get; init; } = Array.Empty<string>();
}

public static class RouteEvalReporter
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    public static RouteEvalReport Build(IReadOnlyList<RouteEvalCaseResult> cases, DateTimeOffset generatedAtUtc)
    {
        var smoke = cases.Where(item => item.IsSmoke && item.Executed).ToList();
        var holdout = cases.Where(item => !item.IsSmoke).ToList();
        var rows = smoke
            .GroupBy(item => (item.Fixture, item.Profile))
            .OrderBy(group => group.Key.Fixture, StringComparer.Ordinal)
            .ThenBy(group => group.Key.Profile, StringComparer.Ordinal)
            .Select(group =>
            {
                var violating = group.Count(item => item.EdgeTagViolations.Count > 0);
                return new RouteEvalFixtureProfileRow
                {
                    Fixture = group.Key.Fixture,
                    Profile = group.Key.Profile,
                    N = group.Count(),
                    Violating = violating,
                    EdgeTagViolationRate = Rate(violating, group.Count()),
                    SampleViolations = group
                        .SelectMany(item => item.EdgeTagViolations.Select(violation => $"{item.Name}: {violation}"))
                        .Take(8)
                        .ToList()
                };
            })
            .ToList();

        var smokeViolating = smoke.Count(item => item.EdgeTagViolations.Count > 0);
        return new RouteEvalReport
        {
            GeneratedAtUtc = generatedAtUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ"),
            Smoke = new RouteEvalSplit
            {
                N = smoke.Count,
                Violating = smokeViolating,
                EdgeTagViolationRate = Rate(smokeViolating, smoke.Count),
                Status = "run",
                Note = "OSM fixture smoke. Violations are graph edge tags (stairs, barrier, kerb, width), not instruction copy."
            },
            HoldoutLabeled = new RouteEvalSplit
            {
                N = holdout.Count,
                Violating = 0,
                EdgeTagViolationRate = 0,
                Status = holdout.Count == 0 ? "empty" : "not_run_on_fixture",
                Note = "Labeled city/holdout ODs that do not snap to the checked-in fixtures. Not executed in lab-evals."
            },
            ByFixtureProfile = rows,
            Vision = new RouteEvalVisionGap
            {
                UkShift = new RouteEvalUkShift()
            }
        };
    }

    public static void Write(string outputDirectory, RouteEvalReport report)
    {
        Directory.CreateDirectory(outputDirectory);
        var jsonPath = Path.Combine(outputDirectory, "metrics.json");
        var summaryPath = Path.Combine(outputDirectory, "SUMMARY.md");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, JsonOptions) + Environment.NewLine);
        File.WriteAllText(summaryPath, RenderSummary(report));
    }

    public static string RenderSummary(RouteEvalReport report)
    {
        var lines = new List<string>
        {
            "# Route eval snapshot",
            "",
            $"Schema: `{report.SchemaVersion}`. Generator: `{report.Generator}`. Generated: `{report.GeneratedAtUtc}`.",
            "",
            "## Splits",
            "",
            $"- **Smoke** (fixture OSM): n={report.Smoke.N}, edge-tag violation rate={report.Smoke.EdgeTagViolationRate:0.000}, status=`{report.Smoke.Status}`.",
            $"- **Holdout / labeled city**: n={report.HoldoutLabeled.N}, status=`{report.HoldoutLabeled.Status}`. {report.HoldoutLabeled.Note}",
            "",
            "## Fixture × profile (edge tags)",
            "",
            "| Fixture | Profile | n | Violating | Rate |",
            "| --- | --- | ---: | ---: | ---: |"
        };

        foreach (var row in report.ByFixtureProfile)
        {
            lines.Add(
                $"| {row.Fixture} | {row.Profile} | {row.N} | {row.Violating} | {row.EdgeTagViolationRate:0.000} |");
        }

        lines.AddRange(
        [
            "",
            "## Vision",
            "",
            $"- UK-shift F1: **{report.Vision.UkShift.Status}** (value `{report.Vision.UkShift.F1?.ToString("0.000") ?? "null"}`). {report.Vision.UkShift.Note}",
            "",
            "This snapshot is pre-production smoke. It is not a city holdout, not k6, and not a production SLO."
        ]);

        return string.Join('\n', lines) + "\n";
    }

    private static double Rate(int violating, int n) => n == 0 ? 0 : Math.Round(violating / (double)n, 3);
}
