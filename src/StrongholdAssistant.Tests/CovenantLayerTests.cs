using System.Text.Json;
using ASPAssistant.Core.Models;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class CovenantLayerTests
{
    [Fact]
    public void LegacyCovenantWithoutFlagRetainsLayerSupport()
    {
        var legacy = JsonSerializer.Deserialize<CovenantInfo>("""{"name":"精准","activateCount":2}""");
        Assert.True(legacy!.HasLayers);
    }

    [Fact]
    public async Task EveryCovenantHasExplicitLayerProfile()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        using var idsDocument = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(data, "covenant_ids.json")));
        using var covenantsDocument = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(data, "covenants.json")));
        var ids = idsDocument.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var covenants = covenantsDocument.RootElement.GetProperty("covenants").EnumerateArray().ToArray();
        Assert.All(covenants, c => Assert.True(c.TryGetProperty("hasLayers", out _)));

        var noLayers = covenants.Where(c => !c.GetProperty("hasLayers").GetBoolean())
            .Select(c => ids[c.GetProperty("name").GetString()!]).Order().ToArray();
        Assert.Equal(["empty", "mani", "solo", "sunt"], noLayers);
    }

    [Fact]
    public async Task HostCatalogExposesLayerProfiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "StrongholdAssistant.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var api = await HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), directory);
            var catalog = (JsonElement)(await api.InvokeAsync("catalog", []))!;
            var covenants = catalog.GetProperty("covenants").EnumerateArray()
                .ToDictionary(c => c.GetProperty("id").GetString()!, c => c.GetProperty("hasLayers").GetBoolean());
            Assert.False(covenants["empty"]);
            Assert.False(covenants["mani"]);
            Assert.False(covenants["solo"]);
            Assert.False(covenants["sunt"]);
            Assert.All(covenants.Where(c => c.Key is not ("empty" or "mani" or "solo" or "sunt")), c => Assert.True(c.Value));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
