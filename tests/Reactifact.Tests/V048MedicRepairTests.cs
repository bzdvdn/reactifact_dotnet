using System.Text.Json;
using Reactifact;
using Reactifact.MedicLabExample;
using Reactifact.RepairExample;
using Medic = Reactifact.MedicLabExample.MedicLabExample;
using Repair = Reactifact.RepairExample.RepairExample;

namespace Reactifact.Tests;

public class V048MedicRepairTests
{
    [Fact]
    public async Task MedicLab_Generates_Ranks_And_Exports_Report()
    {
        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Medic.RunAsync(["--question", "Does vitamin D help?"], output, error));
        Assert.Contains("question: Does vitamin D help?", output.ToString());
        Assert.Contains("answer: Most supported:", output.ToString());
        Assert.Contains("uncertainty:", output.ToString());
        Assert.Contains("[supported]", output.ToString());

        output = new StringWriter();
        Assert.Equal(0, await Medic.RunAsync(["--question", "Does vitamin D help?", "--json"], output, error));
        using (var document = JsonDocument.Parse(output.ToString()))
        {
            var root = document.RootElement;
            Assert.Equal(4, root.GetProperty("ranking").GetArrayLength());
            Assert.Contains("Most supported:", root.GetProperty("answer").GetString());
            var after = await Medic.BuildFlow().BuildApplication().RunAsync(new Question("q"));
            Assert.Equal(4, after.Context.List<Hypothesis>().Count);
            Assert.All(after.Context.List<Hypothesis>(), item => Assert.NotEqual("open", item.Data.Status));
            Assert.Equal(after.Context.List<Evidence>().Count, after.Context.List<Claim>().Count);
            Assert.True(after.Context.List<Evidence>().Count >= 10);
            Assert.True(after.Context.Relations().Count >= 4);
        }

        output = new StringWriter();
        Assert.Equal(0, await Medic.RunAsync(["--help"], output, error));
        Assert.Contains("Usage:", output.ToString());
    }

    [Fact]
    public async Task Repair_Facts_Catalog_Estimate_Replan_And_Csv()
    {
        var info = RepairServices.ParseFacts(Repair.DemoText);
        Assert.Equal("ванная", info.RoomType);
        Assert.Equal(5, info.Area);
        Assert.Equal(2.7, info.CeilingHeight);
        Assert.Equal("минимализм", info.Style);
        Assert.Equal(30_000, info.Budget);
        Assert.Equal(5.02, info.FloorArea);
        Assert.Equal(2.24, info.Length);
        Assert.Equal(8.96, info.Perimeter);
        var incomplete = RepairServices.ParseFacts("привет");
        Assert.Null(incomplete.RoomType);
        Assert.Equal("estimate", RepairServices.RollbackTarget(["budget"]));
        Assert.Equal("design_choice", RepairServices.RollbackTarget(["style", "area"]));
        Assert.Equal("plan", RepairServices.RollbackTarget(["area"]));
        Assert.Equal("collect", RepairServices.RollbackTarget(["area", "room_type"]));

        var catalogPath = Path.Combine(AppContext.BaseDirectory, "data", "price.csv");
        if (!File.Exists(catalogPath))
        {
            catalogPath = Path.Combine(FindRepoRoot(), "examples", "Reactifact.Repair", "data", "price.csv");
        }
        var catalog = RepairServices.LoadCatalog(catalogPath);
        Assert.True(catalog.Count > 1000);
        Assert.Contains("Плитка", RepairServices.FindItem(catalog, "Плитка керамогранит")!.Name);
        Assert.Contains("Клей для плитки", RepairServices.FindItem(catalog, "Клей для плитки")!.Name);

        var output = new StringWriter();
        var error = new StringWriter();
        Assert.Equal(0, await Repair.RunAsync([], output, error));
        Assert.Contains("stage: assistant, approved: True, replanned: False", output.ToString());
        Assert.Contains("total:", output.ToString());
        Assert.Contains("estimate:", output.ToString());

        output = new StringWriter();
        Assert.Equal(0, await Repair.RunAsync(["--budget", "300", "--json"], output, error));
        using (var document = JsonDocument.Parse(output.ToString()))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("replanned").GetBoolean());
            Assert.True(root.GetProperty("approved").GetBoolean());
            Assert.Equal("assistant", root.GetProperty("stage").GetString());
            Assert.Equal(2, root.GetProperty("plan").GetArrayLength());
            Assert.Contains("превышает бюджет", string.Join(" ", root.GetProperty("estimate").GetProperty("warnings").EnumerateArray().Select(item => item.GetString())));
        }

        var directory = Path.Combine(Path.GetTempPath(), "reactifact-repair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var csvPath = Path.Combine(directory, "estimate.csv");
            output = new StringWriter();
            Assert.Equal(0, await Repair.RunAsync(["--csv", csvPath], output, error));
            var bytes = await File.ReadAllBytesAsync(csvPath);
            Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
            var csv = System.Text.Encoding.UTF8.GetString(bytes[3..]);
            Assert.StartsWith("План · Комната: ванная", csv, StringComparison.Ordinal);
            Assert.Contains("Смета", csv);
            Assert.Contains("Итого", csv);

            output = new StringWriter();
            Assert.Equal(1, await Repair.RunAsync(["--text", "привет"], output, error));
            Assert.Contains("Уточните", output.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Reactifact.sln")))
            {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException("Reactifact.sln not found");
    }
}
