using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using NexusCore.Application.Editions;

namespace Nexus.CompositionTests;

/// <summary>
/// The commercial edition's features belong to the commercial host alone: no other host references their projects, wires them in,
/// or turns them on, and with an empty configuration every one of them is off.
/// </summary>
public sealed class CommercialIsolationTests
{
    private static readonly string[] CommercialProjects =
    [
        "Nexus.Integrations.TeamCapacity", "Nexus.Integrations.CommercialWork", "Nexus.Integrations.TeamPerformance",
        "Nexus.Integrations.Plans",
    ];

    private static readonly string[] NewFeatures =
    [
        CommercialFeature.ExecutiveDashboard, CommercialFeature.AuditTrail, CommercialFeature.TeamCapacity, CommercialFeature.DeadlineExtensions,
        CommercialFeature.TaskPool, CommercialFeature.PerformanceReport, CommercialFeature.Escalation, CommercialFeature.Okr, CommercialFeature.PendingStatus, CommercialFeature.Plans,
    ];

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "NexusCore.sln"))) root = root.Parent!;
        return root.FullName;
    }

    [Fact]
    public void OnlyTheCommercialHost_ReferencesOrWiresTheCommercialProjects()
    {
        foreach (var host in new[] { "TM-PostBank-Api", "TM-Tejarat-Api", "PM-PostBank-Api" })
        {
            var dir = Path.Combine(Root(), host);
            var text = File.ReadAllText(Path.Combine(dir, host + ".csproj")) + File.ReadAllText(Path.Combine(dir, "Program.cs"));
            foreach (var project in CommercialProjects)
            {
                Assert.DoesNotContain(project, text);
            }

            Assert.DoesNotMatch(new Regex(@"AddCommercialPermissions|AddCommercialPlans|UsePlanGate|MapPlanEndpoints|AddCommercialWork|AddTeamCapacity|AddTeamPerformance|MapOkrEndpoints|MapTaskPoolEndpoints|MapDeadlineExtensionEndpoints|MapTeamCapacityEndpoints|MapTeamPerformanceEndpoints"), text);
        }
    }

    [Fact]
    public void NoOtherProject_DependsOnTheCommercialProjects()
    {
        foreach (var csproj in Directory.GetFiles(Root(), "*.csproj", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(csproj);
            if (CommercialProjects.Contains(name) || name is "TM-Commercial-Api" or "Nexus.CompositionTests") continue;
            var text = File.ReadAllText(csproj);
            foreach (var project in CommercialProjects)
            {
                Assert.DoesNotContain(project, text);
            }
        }
    }

    [Fact]
    public void OnlyTheCommercialHost_TurnsTheEditionOn()
    {
        foreach (var settings in Directory.GetFiles(Root(), "appsettings*.json", SearchOption.AllDirectories)
                     .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            if (settings.Contains("TM-Commercial-Api")) continue;
            var text = File.ReadAllText(settings);
            Assert.DoesNotMatch(new Regex(@"""Commercial""\s*:\s*true", RegexOptions.IgnoreCase), text);
            foreach (var feature in NewFeatures)
            {
                Assert.DoesNotMatch(new Regex($@"""{feature}""\s*:\s*true", RegexOptions.IgnoreCase), text);
            }
        }
    }

    [Fact]
    public void WithAnEmptyConfiguration_EveryNewFeatureIsOff_AndTheCommercialSettingTurnsThemAllOn()
    {
        var empty = new ConfigurationBuilder().Build();
        var commercial = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Edition:Commercial"] = "true" }).Build();
        foreach (var feature in NewFeatures)
        {
            Assert.False(EditionFeatures.IsEnabled(empty, feature), feature);
            Assert.True(EditionFeatures.IsEnabled(commercial, feature), feature);
            Assert.Contains(feature, CommercialFeature.All);
        }
    }
}
