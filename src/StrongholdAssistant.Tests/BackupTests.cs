using System.Text.Json;
using System.Text.Json.Nodes;
using ASPAssistant.Core.Models;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "StrongholdAssistant.Tests", Guid.NewGuid().ToString("N"));
    private Task<HostApi> CreateApi() => HostApi.CreateAsync(Path.Combine(AppContext.BaseDirectory, "data"), _directory);
    private string BackupPath => Path.Combine(_directory, "export.json");
    private static string Json<T>(T value) => JsonSerializer.Serialize(value, HostApi.JsonOptions);

    [Fact]
    public async Task OldBackupWithoutUiSkinImportsAsFollow()
    {
        var api = await CreateApi();
        api.SaveSettings(api.Settings with { UiSkin = "ursus" });
        await api.ExportBackupAsync(BackupPath);
        var root = JsonNode.Parse(await File.ReadAllTextAsync(BackupPath))!;
        root["settings"]!.AsObject().Remove("uiSkin");
        root.AsObject().Remove("tips");
        await File.WriteAllTextAsync(BackupPath, root.ToJsonString());
        var selection = await api.ReadBackupAsync(BackupPath);
        await api.ImportDataAsync(selection.Token, "replace");
        Assert.Equal(0, selection.Summary.Tips);
        Assert.Empty(api.Tips());
        Assert.Equal("follow", api.Settings.UiSkin);
        Assert.Equal("follow", api.SettingsStore.LoadSettings().UiSkin);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("merge")]
    public async Task BackupResetsCloudStateAndImportPreservesLocalStateWithFreshLineupTime(string mode)
    {
        var api = await CreateApi();
        var lineup = await AddLineup(api, "备份阵容");
        var cloud = new CloudSyncState(true, "cursor", "pushed", "prefs", [new("deleted", "time")]) { Account = "local-account" };
        api.SaveSettings(api.Settings with { CloudSync = cloud });
        await api.ExportBackupAsync(BackupPath);
        var root = JsonNode.Parse(await File.ReadAllTextAsync(BackupPath))!;
        Assert.Equal(Json(new CloudSyncState(false, null, null, null, [])), root["settings"]!["cloudSync"]!.ToJsonString());
        root["settings"]!["cloudSync"] = JsonSerializer.SerializeToNode(cloud with { Account = "backup-account" }, HostApi.JsonOptions);
        await File.WriteAllTextAsync(BackupPath, root.ToJsonString());
        var selection = await api.ReadBackupAsync(BackupPath);
        var before = DateTime.UtcNow;
        await api.ImportDataAsync(selection.Token, mode);
        Assert.Equal(Json(cloud), Json(api.Settings.CloudSync));
        Assert.Equal(Json(cloud), Json(api.SettingsStore.LoadSettings().CloudSync));
        var imported = Assert.Single(await api.LineupsAsync());
        Assert.True(imported.UpdatedAt > before);
        Assert.Equal(Json(lineup with { UpdatedAt = imported.UpdatedAt }), Json(imported));
    }
    private static Task<LineupDto> AddLineup(HostApi api, string name) => api.SaveLineupAsync(
        new("", name, [new("折光", "yan", true)], "user", "备注", DateTime.UtcNow)
        { Goals = [new("yan", 1)], Equipment = ["虹彩活血饮料"] });

    [Fact]
    public async Task ReplaceRoundTripPreservesLineupsSettingsSessionAndDock()
    {
        var api = await CreateApi();
        var lineup = await AddLineup(api, "原阵容");
        var settings = new SettingsDto("closure", false, false)
        {
            AlwaysOnTop = true, HideFromTaskbar = true, UiScale = JsonSerializer.SerializeToElement(1.5),
            FollowGame = false, CollapseMode = "up",
            FocusCovenants = ["yan"], FocusOperators = ["折光"], PinnedLineups = [lineup.Id]
        };
        api.SaveSettings(settings);
        api.SettingsStore.SaveDock(new(420, new SidePanelOffset(12, 34), new SidePanelOffset(56, 78)));
        await api.SaveSessionAsync(new(lineup.Id, ["折光"], ["车尔尼"]));
        var session = await File.ReadAllTextAsync(Path.Combine(_directory, "session.json"));
        var dock = api.SettingsStore.LoadDock();
        await api.ExportBackupAsync(BackupPath);
        var root = JsonNode.Parse(await File.ReadAllTextAsync(BackupPath))!.AsObject();
        Assert.Equal(new[] { "format", "version", "appVersion", "exportedAt", "settings", "lineups", "history", "deletedSklandIds", "tips" }, root.Select(p => p.Key));
        Assert.Equal("stronghold-assistant-backup", root["format"]!.GetValue<string>());
        Assert.Equal(1, root["version"]!.GetValue<int>());
        Assert.Equal("github", root["settings"]!["updateSource"]!.GetValue<string>());
        Assert.Equal("", root["settings"]!["mirrorChyanCdk"]!.GetValue<string>());
        var selection = await api.ReadBackupAsync(BackupPath);
        Assert.Equal(1, selection.Summary.Lineups);
        Assert.Equal(1, selection.Summary.FocusCovenants);
        Assert.Equal(1, selection.Summary.FocusOperators);
        api.SaveSettings(new("terminal", true, true) { PinnedLineups = ["local-only"] });
        await api.SaveLineupAsync(lineup with { Name = "修改过" });
        await api.ImportDataAsync(selection.Token, "replace");
        var imported = Assert.Single(await api.LineupsAsync());
        Assert.True(imported.UpdatedAt > lineup.UpdatedAt);
        Assert.Equal(Json(lineup with { UpdatedAt = imported.UpdatedAt }), Json(imported));
        Assert.Equal(Json(settings), Json(api.Settings));
        Assert.Equal(session, await File.ReadAllTextAsync(Path.Combine(_directory, "session.json")));
        Assert.Equal(dock, api.SettingsStore.LoadDock());
    }

    [Fact]
    public async Task MergeOverwritesSameIdAddsNewIdAndUnionsFocusAndPinsWithoutChangingPreferences()
    {
        var api = await CreateApi();
        var same = await AddLineup(api, "备份名称");
        var added = await AddLineup(api, "备份新增");
        api.SaveSettings(new("closure", false, false)
        { FocusCovenants = ["yan"], FocusOperators = ["折光"], PinnedLineups = [same.Id, added.Id] });
        await api.ExportBackupAsync(BackupPath);
        var selection = await api.ReadBackupAsync(BackupPath);
        await api.DeleteLineupAsync(added.Id);
        await api.SaveLineupAsync(same with { Name = "本地名称" });
        var retained = await AddLineup(api, "本地保留");
        var current = new SettingsDto("ursus", true, true)
        {
            UiScale = JsonSerializer.SerializeToElement(2), AlwaysOnTop = true,
            FocusCovenants = ["yan", "siracusa"], FocusOperators = ["车尔尼"], PinnedLineups = [retained.Id, same.Id]
        };
        api.SaveSettings(current);
        await api.SaveSessionAsync(new(same.Id, ["折光"], ["车尔尼"]));
        var session = Json(await api.SessionAsync());
        await api.ImportDataAsync(selection.Token, "merge");
        var lineups = await api.LineupsAsync();
        Assert.Equal(3, lineups.Length);
        var imported = lineups.Single(l => l.Id == same.Id);
        Assert.True(imported.UpdatedAt > same.UpdatedAt);
        Assert.Equal(Json(same with { UpdatedAt = imported.UpdatedAt }), Json(imported));
        Assert.Contains(lineups, l => l.Id == added.Id);
        Assert.Contains(lineups, l => l.Id == retained.Id);
        Assert.Equal(Json(current with
        {
            FocusOperators = ["车尔尼", "折光"], PinnedLineups = [retained.Id, same.Id, added.Id]
        }), Json(api.Settings));
        Assert.Equal(session, Json(await api.SessionAsync()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidFormatOrUnknownOperatorUsesSpecifiedError(bool unknownOperator)
    {
        var api = await CreateApi();
        await AddLineup(api, "阵容");
        await api.ExportBackupAsync(BackupPath);
        var root = JsonNode.Parse(await File.ReadAllTextAsync(BackupPath))!;
        if (unknownOperator) root["lineups"]![0]!["members"]![0]!["name"] = "不存在的干员";
        else root["format"] = "other";
        await File.WriteAllTextAsync(BackupPath, root.ToJsonString());
        var error = await Assert.ThrowsAsync<ArgumentException>(() => api.ReadBackupAsync(BackupPath));
        Assert.Equal("这不是有效的备份文件，或者来自不兼容的版本。", error.Message);
    }

    [Fact]
    public async Task ImportBacksUpCurrentDataAndClearsOnlyMissingTarget()
    {
        var api = await CreateApi();
        api.SaveSettings(new("terminal", true, true));
        await api.ExportBackupAsync(BackupPath);
        var selection = await api.ReadBackupAsync(BackupPath);
        var old = await AddLineup(api, "导入前阵容");
        api.SaveSettings(new("ursus", false, false) { FocusOperators = ["折光"] });
        var settings = JsonSerializer.SerializeToNode(api.Settings, HostApi.JsonOptions)!.AsObject();
        // 本机操作授权不随备份导出，其他设置应完整保留。
        settings.Remove("control");
        await api.SaveSessionAsync(new(old.Id, ["折光"], ["车尔尼"]));
        await api.ImportDataAsync(selection.Token, "replace");
        var safetyPath = Assert.Single(Directory.GetFiles(Path.Combine(_directory, "backups"), "导入前-*.json"));
        var root = JsonNode.Parse(await File.ReadAllTextAsync(safetyPath))!;
        Assert.True(JsonNode.DeepEquals(settings, root["settings"]));
        Assert.Equal(Json(old), root["lineups"]![0]!.ToJsonString());
        Assert.Empty(await api.LineupsAsync());
        var session = await api.SessionAsync();
        Assert.Null(session.TargetLineupId);
        Assert.Equal(new[] { "折光" }, session.Owned);
        Assert.Equal(new[] { "车尔尼" }, session.Tracked);
    }

    [Theory]
    [InlineData("replace")]
    [InlineData("merge")]
    public async Task BackupOmitsCdkAndImportKeepsLocalCdk(string mode)
    {
        var api = await CreateApi();
        api.SaveSettings(api.Settings with { UpdateSource = "mirrorchyan", MirrorChyanCdk = "export-secret" });
        await api.ExportBackupAsync(BackupPath);
        var root = JsonNode.Parse(await File.ReadAllTextAsync(BackupPath))!;
        Assert.Equal("", root["settings"]!["mirrorChyanCdk"]!.GetValue<string>());
        root["settings"]!["mirrorChyanCdk"] = "import-secret";
        await File.WriteAllTextAsync(BackupPath, root.ToJsonString());
        var selection = await api.ReadBackupAsync(BackupPath);
        api.SaveSettings(api.Settings with { MirrorChyanCdk = "local-secret" });
        await api.ImportDataAsync(selection.Token, mode);
        Assert.Equal("local-secret", api.Settings.MirrorChyanCdk);
        Assert.Equal("local-secret", api.SettingsStore.LoadSettings().MirrorChyanCdk);
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("replace")]
    public async Task TipsRoundTripThroughBridgeAndBackup(string mode)
    {
        var api = await CreateApi();
        var input = JsonSerializer.SerializeToElement(new
        {
            id = "", createdAt = "", updatedAt = "", kind = "pitfall", text = "旧记录",
            targets = new[] { new { kind = "boss", id = "boss-id" } }, gameVersion = "2.8.01", sharedId = "shared", @fixed = true
        });
        var saved = Assert.IsType<MyTip>(await api.InvokeAsync("saveTip", [input]));
        Assert.Matches("^[0-9a-f]{32}$", saved.Id);
        Assert.Equal(saved.UpdatedAt, saved.CreatedAt);
        var modified = JsonSerializer.SerializeToNode(saved, HostApi.JsonOptions)!;
        modified["text"] = "新记录";
        var edited = Assert.IsType<MyTip>(await api.InvokeAsync("saveTip", [JsonSerializer.SerializeToElement(modified)]));
        Assert.Equal(saved.CreatedAt, edited.CreatedAt);
        Assert.Equal("新记录", edited.Fields["text"].GetString());
        var cloud = edited with { Id = "another", UpdatedAt = "2025-01-01T00:00:00.000Z" };
        var result = Assert.IsType<MyTip[]>(await api.InvokeAsync("putTips",
            [JsonSerializer.SerializeToElement(new[] { cloud }, HostApi.JsonOptions), JsonSerializer.SerializeToElement(Array.Empty<string>())]));
        Assert.Equal(new[] { saved.Id, cloud.Id }, result.Select(t => t.Id));
        Assert.Equal(Json(cloud), Json(result[1]));
        await api.ExportBackupAsync(BackupPath);
        var selection = await api.ReadBackupAsync(BackupPath);
        Assert.Equal(2, selection.Summary.Tips);
        await api.InvokeAsync("deleteTip", [JsonSerializer.SerializeToElement(edited.Id)]);
        Assert.Equal(cloud.Id, Assert.Single(api.Tips()).Id);
        api.PutTips([cloud with { UpdatedAt = saved.UpdatedAt }, edited with { Id = "local" }], []);
        await api.ImportDataAsync(selection.Token, mode);
        var restarted = await CreateApi();
        var imported = Assert.IsType<MyTip[]>(await restarted.InvokeAsync("tips", []));
        Assert.Equal(mode == "merge" ? 3 : 2, imported.Length);
        Assert.Equal(Json(edited), Json(imported.Single(t => t.Id == saved.Id)));
        Assert.Equal(Json(cloud), Json(imported.Single(t => t.Id == cloud.Id)));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
