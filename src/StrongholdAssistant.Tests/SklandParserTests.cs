using System.Text.Json.Nodes;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class SklandParserTests
{
    private const string Url = "https://game.skland.com/arknights/stronghold-guide/detail?header=0&guideId=123";
    // 手写样本，不保存真实响应或账号资料。
    private const string GuideJson = """
        {"code":0,"data":{
          "guide":{"invalid":0,"poster":{"nickname":"测试作者"},
          "guide":{"title":"测试攻略","strategyIds":["band_bonus"],"versionId":"V3_1","tabs":[
            {"tabType":1,"startRound":0,"endRound":0,
             "recChars":[{"charId":"char_171_bldsk","mergeLevel":1,"skillId":"skchr_bldsk_2","moduleId":"uniequip_002_bldsk"}],
             "recItems":[{"itemId":"chess_item_6_03_e_a"}],
             "activeBonds":{"seasonBondIds":["kjeragShip"],"regularBondIds":["docShip"]},
             "operationIdea":"第一行\n第二行"},
            {"tabType":2,"startRound":1,"endRound":5,
             "recChars":[{"charId":"char_1027_greyy2","mergeLevel":0,"skillId":"","moduleId":""}],"recItems":[],
             "activeBonds":{"seasonBondIds":[],"regularBondIds":[]},"operationIdea":""}
          ]}}}}
        """;

    [Fact]
    public void GuidePreservesStagesAndAllowsMissingStrategies()
    {
        var guide = SklandParser.ParseGuide(GuideJson, Url);
        Assert.Equal("https://game.skland.com/arknights/stronghold-guide/detail?guideId=123", guide.Url);
        Assert.Equal("测试攻略", guide.Title);
        Assert.Equal("测试作者", guide.Author);
        Assert.Equal("V3_1", guide.VersionId);
        Assert.Equal(["band_bonus"], guide.Strategies);
        Assert.Equal(2, guide.Stages.Length);
        Assert.Equal(["kjerag", "doc"], guide.Stages[0].Covenants);
        Assert.Equal(["chess_item_6_03_e_a"], guide.Stages[0].Equipment);
        Assert.Equal("第一行\n第二行", guide.Stages[0].Notes);
        Assert.True(Assert.Single(guide.Stages[0].Operators).Elite);
        Assert.False(Assert.Single(guide.Stages[1].Operators).Elite);
        Assert.Equal("skchr_bldsk_2", guide.Stages[0].Operators[0].Skill);
        Assert.Equal("uniequip_002_bldsk", guide.Stages[0].Operators[0].Module);
        var empty = System.Text.Json.JsonSerializer.SerializeToElement(guide.Stages[1].Operators[0], HostApi.JsonOptions);
        Assert.False(empty.TryGetProperty("skill", out _));
        Assert.False(empty.TryGetProperty("module", out _));
        Assert.Equal("FORMATION", guide.Stages[0].Type);
        Assert.Equal("2", guide.Stages[1].Type);
        Assert.Equal(1, guide.Stages[1].StartRound);
        Assert.Equal(5, guide.Stages[1].EndRound);
        var missing = JsonNode.Parse(GuideJson)!;
        missing["data"]!["guide"]!["guide"]!.AsObject().Remove("strategyIds");
        Assert.Empty(SklandParser.ParseGuide(missing.ToJsonString(), Url).Strategies);
    }

    [Theory]
    [InlineData("char_1037_amiya3", "skchr_amiya3_1", "uniequip_002_amiya3")]
    [InlineData("char_1001_amiya2", "skchr_amiya2_1", null)]
    public void GuideUsesCatalogIdForAmiyaForms(string charId, string skill, string? module)
    {
        var root = JsonNode.Parse(GuideJson)!;
        var op = root["data"]!["guide"]!["guide"]!["tabs"]![0]!["recChars"]![0]!;
        op["charId"] = charId;
        op["skillId"] = skill;
        op["moduleId"] = module;

        var guide = SklandParser.ParseGuide(root.ToJsonString(), Url);
        Assert.Equal(new SklandOperator("char_002_amiya", true, skill, module), Assert.Single(guide.Stages[0].Operators));
        Assert.Equal("char_1027_greyy2", Assert.Single(guide.Stages[1].Operators).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GuideAllowsEmptyOptionalFieldsAcrossFiveStages(bool missing)
    {
        var root = JsonNode.Parse(GuideJson)!;
        var wrapper = root["data"]!["guide"]!;
        var guide = wrapper["guide"]!;
        var tabs = guide["tabs"]!.AsArray();
        while (tabs.Count < 5) tabs.Add(tabs[1]!.DeepClone());
        for (var i = 1; i < 5; i++)
        {
            tabs[i]!["startRound"] = new[] { 1, 4, 8, 11 }[i - 1];
            tabs[i]!["endRound"] = new[] { 3, 7, 10, 13 }[i - 1];
        }
        void Empty(JsonNode node, string name)
        {
            if (missing) node.AsObject().Remove(name);
            else node[name] = null;
        }
        Empty(tabs[4]!, "activeBonds");
        Empty(tabs[2]!["activeBonds"]!, "seasonBondIds");
        Empty(tabs[2]!["activeBonds"]!, "regularBondIds");
        Empty(tabs[3]!, "recChars");
        Empty(tabs[3]!, "recItems");
        Empty(tabs[3]!, "operationIdea");
        Empty(tabs[1]!["recChars"]![0]!, "mergeLevel");
        Empty(guide, "strategyIds");
        Empty(wrapper["poster"]!, "nickname");

        var parsed = SklandParser.ParseGuide(root.ToJsonString(), Url);
        Assert.Equal(5, parsed.Stages.Length);
        Assert.Empty(parsed.Stages[4].Covenants);
        Assert.Empty(parsed.Stages[2].Covenants);
        Assert.Empty(parsed.Stages[3].Operators);
        Assert.Empty(parsed.Stages[3].Equipment);
        Assert.Equal("", parsed.Stages[3].Notes);
        Assert.Null(parsed.Stages[1].Operators[0].Module);
        Assert.False(parsed.Stages[1].Operators[0].Elite);
        Assert.Empty(parsed.Strategies);
        Assert.Equal("", parsed.Author);
    }

    [Fact]
    public void MissingRequiredTabsReportsTechnicalDetails()
    {
        var root = JsonNode.Parse(GuideJson)!;
        root["data"]!["guide"]!["guide"]!.AsObject().Remove("tabs");
        var error = Assert.Throws<SklandException>(() => SklandParser.ParseGuide(root.ToJsonString(), Url));
        var lines = error.Message.Split('\n');
        Assert.Equal("森空岛攻略的数据结构已变化，暂时无法读取。", lines[0]);
        Assert.StartsWith("KeyNotFoundException: ", lines[1]);
        Assert.True(lines[1].Length > "KeyNotFoundException: ".Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HistoryAllowsEmptyOptionalArrays(bool missing)
    {
        var root = JsonNode.Parse("""
            {"code":0,"data":{"records":[
              {"id":"empty","bandId":"","chessSquad":null,
               "completeState":0,"gameStartTs":"0","gameEndTs":"0","coinCost":0,"killCnt":0,
               "bondInfo":null,"acBossInfo":null,"modeType":"SINGLE","modeDifficulty":"NORMAL","passRound":8,"versionId":"V3_1"},
              {"id":"no-equips","bandId":"","chessSquad":[
                {"charId":"char_171_bldsk","chessId":"a","chessInfo":{"goldenChessId":"b"},"equips":null}],
               "completeState":0,"gameStartTs":"0","gameEndTs":"0","coinCost":0,"killCnt":0,
               "bondInfo":null,"acBossInfo":null,"modeType":"SINGLE","modeDifficulty":"NORMAL","passRound":8,"versionId":"V3_1"}
            ]}}
            """)!;
        if (missing)
        {
            var records = root["data"]!["records"]!;
            records[0]!.AsObject().Remove("chessSquad");
            records[1]!["chessSquad"]![0]!.AsObject().Remove("equips");
            foreach (var record in records.AsArray())
            {
                record!.AsObject().Remove("bondInfo");
                record.AsObject().Remove("acBossInfo");
            }
        }
        var parsed = SklandParser.ParseHistory(root.ToJsonString())!;
        Assert.Empty(parsed[0].Operators);
        Assert.Single(parsed[1].Operators);
        Assert.All(parsed, record =>
        {
            Assert.Empty(record.Equipment);
            Assert.Empty(record.Covenants);
            Assert.Empty(record.Bosses);
        });
    }

    [Fact]
    public void GuideRejectsInvalidOrNonzeroCode()
    {
        var invalid = JsonNode.Parse(GuideJson)!;
        invalid["data"]!["guide"]!["invalid"] = 1;
        foreach (var json in new[] { invalid.ToJsonString(), "{\"code\":1}" })
            Assert.Equal("这篇攻略不存在或已失效。",
                Assert.Throws<ArgumentException>(() => SklandParser.ParseGuide(json, Url)).Message);
    }

    [Fact]
    public void HistoryReturnsNullForNonzeroCode()
    {
        Assert.Null(SklandParser.ParseHistory("{\"code\":1}"));
    }

    [Fact]
    public void HistoryUsesCatalogIdForMedicAmiyaAndKeepsLoadout()
    {
        const string json = """
            {"code":0,"data":{"records":[
              {"id":"medic","bandId":"","chessSquad":[
                {"charId":"char_1037_amiya3","chessId":"a","chessInfo":{"goldenChessId":"b"},
                 "skillId":"skchr_amiya3_2","moduleId":"uniequip_002_amiya3"}],
               "completeState":1,"gameStartTs":"0","gameEndTs":"60","coinCost":0,"killCnt":0,
               "modeType":"SINGLE","modeDifficulty":"NORMAL","passRound":15,"versionId":"V3_1"}
            ]}}
            """;
        var record = Assert.Single(SklandParser.ParseHistory(json)!);
        Assert.Equal(new SklandOperator("char_002_amiya", false, "skchr_amiya3_2", "uniequip_002_amiya3"),
            Assert.Single(record.Operators));
    }

    [Fact]
    public void HistoryConvertsSecondsAndEliteLevelAndSortsNewestFirst()
    {
        const string json = """
            {"code":0,"data":{"records":[
              {"id":"older","bandId":"","chessSquad":[
                {"charId":"char_171_bldsk","chessId":"chess_a","chessInfo":{"goldenChessId":"chess_b"},"equips":[]}],
               "completeState":0,"gameStartTs":"0","gameEndTs":"0","coinCost":0,"killCnt":0,
               "bondInfo":[],"acBossInfo":[],"modeType":"SINGLE","modeDifficulty":"NORMAL","passRound":8,"versionId":"V3_1"},
              {"id":"newer","bandId":"band_mech","chessSquad":[
                {"charId":"char_1027_greyy2","chessId":"chess_b","chessInfo":{"goldenChessId":"chess_b"},
                 "skillId":"skchr_greyy2_2","moduleId":"uniequip_002_greyy2",
                 "equips":[{"equipId":"equip_1"},{"equipId":"equip_2"}]},
                {"charId":"char_171_bldsk","chessId":"other_a","chessInfo":{"goldenChessId":"other_b"},
                 "equips":[{"equipId":"equip_3"}]}],
               "completeState":1,"gameStartTs":"30","gameEndTs":"60","coinCost":95,"killCnt":92,
               "bondInfo":[{"bondId":"skillfulShip","layer":32,"activate":1}],
               "acBossInfo":[{"bossId":"boss_2","isKilled":true},{"bossId":"boss_9","isKilled":false},
                 {"bossId":"boss_5","isKilled":false},{"bossId":"unknown","isKilled":true}],
               "modeType":"MULTI","modeDifficulty":"ABYSS","passRound":15,"versionId":"V3_1"}
            ]}}
            """;
        var records = SklandParser.ParseHistory(json);
        Assert.NotNull(records);
        Assert.Equal(["newer", "older"], records.Select(r => r.Id));
        Assert.Equal("1970-01-01T00:01:00.0000000Z", records[0].Time);
        Assert.Equal("1970-01-01T00:00:00.0000000Z", records[1].Time);
        Assert.True(records[0].Operators[0].Elite);
        Assert.Equal("skchr_greyy2_2", records[0].Operators[0].Skill);
        Assert.Equal("uniequip_002_greyy2", records[0].Operators[0].Module);
        Assert.Null(records[1].Operators[0].Skill);
        Assert.Null(records[1].Operators[0].Module);
        Assert.False(records[0].Operators[1].Elite);
        Assert.False(Assert.Single(records[1].Operators).Elite);
        Assert.Equal("band_mech", records[0].StrategyId);
        Assert.Null(records[1].StrategyId);
        Assert.Equal(["equip_1", "equip_2", "equip_3"], records[0].Equipment);
        Assert.True(records[0].Success);
        Assert.False(records[1].Success);
        Assert.Equal("1970-01-01T00:00:30.0000000Z", records[0].StartTime);
        Assert.Equal(95, records[0].CoinSpent);
        Assert.Equal(92, records[0].Kills);
        Assert.Equal(new SklandCovenant("skillful", 32), Assert.Single(records[0].Covenants));
        Assert.Equal([new SklandBoss("enemy_9017_achunt", true, false), new SklandBoss("enemy_9017_achunt", false, true),
            new SklandBoss("boss_5", false, false), new SklandBoss("unknown", true)], records[0].Bosses);
        Assert.Equal("MULTI", records[0].Mode);
        Assert.Equal("ABYSS", records[0].Difficulty);
        Assert.Equal(15, records[0].PassRound);
    }

    [Fact]
    public void HistoryPreservesEmptySlotsDuplicatesAndPartialResults()
    {
        var records = SklandParser.ParseHistory("""
            {"code":0,"data":{"records":[
              {"id":"slots","modeType":"MULTI","gameStartTs":"1794448806","gameEndTs":1794450109,
               "completeState":0,"chessSquad":[
                 {"charId":"one","equips":[null,{"equipId":"item"}]},
                 {"charId":"two","equips":[{"equipId":"item"},{"equipId":""},{},null]},
                 {"charId":"three","equips":[]},{"charId":"four"}],
               "acBossInfo":[{"bossId":"boss_2","isHidden":true},{"bossId":"future","isKilled":false}]},
              {"id":"partial","modeType":"SINGLE","gameEndTs":"60","gameStartTs":"bad","bondInfo":[{"bondId":"docShip"}]},
              {"id":"empty","modeType":"SINGLE","gameEndTs":"30","acBossInfo":[]}
            ]}}
            """)!;
        var record = records[0];
        Assert.Equal(1303, (DateTimeOffset.Parse(record.Time!) - DateTimeOffset.Parse(record.StartTime!)).TotalSeconds);
        Assert.Equal<string?[]>([null, "item"], record.Operators[0].Equipment!);
        Assert.Equal<string?[]>(["item", null, null, null], record.Operators[1].Equipment!);
        Assert.Empty(record.Operators[2].Equipment!);
        Assert.Null(record.Operators[3].Equipment);
        Assert.Equal(["item", "item"], record.Equipment);
        Assert.Equal(new SklandBoss("enemy_9017_achunt", null, true), record.Bosses[0]);
        Assert.Equal(new SklandBoss("future", false, null), record.Bosses[1]);
        Assert.Null(records[1].StartTime);
        Assert.Null(records[1].Success);
        Assert.Null(records[1].Covenants[0].Layer);
        Assert.False(records[1].BossesRecorded);
        Assert.True(records[2].BossesRecorded);
    }

    [Theory]
    [InlineData(8, "enemy_9013_acstmk")]
    [InlineData(9, "enemy_9017_achunt")]
    [InlineData(10, "enemy_9021_acduml")]
    [InlineData(14, "enemy_9029_acfnc")]
    [InlineData(15, "enemy_9035_acspider")]
    [InlineData(16, "enemy_9037_aceel")]
    public void HiddenVariantIsIdentifiedBeforeMappingToCatalog(int id, string enemy)
    {
        var json = """
            {"code":0,"data":{"records":[{"id":"hidden","modeType":"MULTI","gameEndTs":"60",
             "acBossInfo":[{"bossId":"boss_NUMBER","isKilled":true}]}]}}
            """.Replace("NUMBER", id.ToString());
        Assert.Equal(new SklandBoss(enemy, true, true), Assert.Single(SklandParser.ParseHistory(json)![0].Bosses));
    }
}
