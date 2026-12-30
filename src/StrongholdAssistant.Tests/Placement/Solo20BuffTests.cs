using ASPAssistant.Core.Placement;

namespace StrongholdAssistant.Tests;

public class Solo20BuffTests
{
    private const string Version = "act3autochess@V3_1_1";

    [Theory]
    [InlineData(1, 1.1, 1.2, 1.2)]
    [InlineData(2, 1.21, 1.44, 1.44)]
    [InlineData(3, 1.21, 1.44, 1.44)]
    [InlineData(4, 1.331, 1.728, 1.728)]
    [InlineData(5, 1.331, 2.0736, 1.728)]
    [InlineData(6, 1.4641, 2.48832, 2.0736)]
    [InlineData(7, 1.4641, 2.985984, 2.48832)]
    [InlineData(8, 1.4641, 2.985984, 2.48832)]
    [InlineData(9, 1.4641, 3.73248, 2.48832)]
    [InlineData(10, 1.61051, 4.6656, 2.48832)]
    [InlineData(11, 1.771561, 5.59872, 2.985984)]
    [InlineData(12, 1.771561, 6.718464, 2.985984)]
    [InlineData(13, 1.9487171, 7.7262336, 3.4338816)]
    public void ScheduleAndExclusions(int round, double atk, double hp, double limitedHp)
    {
        var ordinary = Solo20Buffs.For(round, "enemy_1007_slime");
        Assert.Equal(atk, ordinary.Atk, 9);
        Assert.Equal(hp, ordinary.Hp, 9);
        Assert.Equal(limitedHp, Solo20Buffs.For(round, "enemy_9016_acstmr").Hp, 9);
        Assert.Equal((1d, 1d, 0d, 1d), Solo20Buffs.For(round, "enemy_9012_acloon"));
    }

    [Fact]
    public async Task UseSoloGroupsAndScaleOnlyInVerifiedRounds()
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var adapter = await PlacementAdapter.LoadAsync(data);
        var store = GarrisonSpawnStore.Load(data)!;
        var ordinary = store.Profile("enemy_1007_slime", 1, 1, 1)!;
        var groups = adapter.RoundStreams(1, "mode_single_20", true, [], null, Version);
        var profile = groups.SelectMany(g => g.Spawns).First(s => s.Profile.Name == ordinary.Name).Profile;
        Assert.Equal(ordinary.Atk * 1.1, profile.Atk, 6);
        Assert.Equal(ordinary.Hp * 1.2, profile.Hp, 6);
        Assert.Equal(store.Streams(1, "mode_single_20", []).Select(x => x.Label), groups.Select(x => x.Label));
        foreach (var (mode, version, round) in new[] {
            ("mode_single_20", "act3autochess@V3_1", 1), ("mode_single_19", Version, 1),
            ("mode_single_20", Version, 14), ("mode_single_20", Version, 15) })
        {
            var expected = store.Streams(round, "mode_multi_funny", []);
            var actual = adapter.RoundStreams(round, mode, true, [], null, version);
            Assert.Equal(expected.SelectMany(Stats), actual.SelectMany(Stats));
        }
        static IEnumerable<(string, double, double)> Stats(RoundStream s) =>
            s.Spawns.Select(p => (s.Label, p.Profile.Atk, p.Profile.Hp));
    }
}
