namespace Majik.Client.Session.Tests;

/// <summary>A UI scenario's client outlives the test's <c>ClientApp</c> and may still write into the
/// folder it was given, so deleting the folder under it fails now and then. Folders are deleted
/// through <c>ScenarioTest.DeleteFolders</c>, which ends the client first.</summary>
public sealed class ScenarioFolderGuardTests
{
    [Fact]
    public void NoScenarioDeletesAFolderItself()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "Majik.Client.sln"))) root = root.Parent;
        root.Should().NotBeNull("the repository is found from the test output");
        var scenarios = Path.Combine(root!.FullName, "tests", "Majik.Client.UiScenarios");

        var offenders = Directory.EnumerateFiles(scenarios, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => Path.GetFileName(f) != "ScenarioTest.cs")
            .Where(f => File.ReadAllText(f) is var text && (text.Contains("Directory.Delete(") || text.Contains(".Delete(recursive")
                || text.Contains(".Delete(true)")))
            .Select(Path.GetFileName).ToList();

        offenders.Should().BeEmpty("ScenarioTest.DeleteFolders ends the client before it deletes");
    }
}
