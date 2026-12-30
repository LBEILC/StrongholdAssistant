namespace ASPAssistant.Core.Placement;

// 规程 20 下半的普通回合。回合顺序见 AlphaArk v0.3.1 enemy_buffs_single20，
// 倍率与两组排除项按游戏表 V3_1_1 的 effectBuffInfoDataDict 核对，来源见 ASSETS.md。
internal static class Solo20Buffs
{
    internal static bool Applies(string? mode, string? version, int round) =>
        mode == "mode_single_20" && version == "act3autochess@V3_1_1" && round is >= 1 and <= 13;

    // 每回合新发放的效果。2_3、16 和 38 的生命部分另有排除名单。
    private static readonly (double Atk, double Hp, double ExtraHp)[] Effects =
    [
        (1.1, 1.2, 1), (1.1, 1.2, 1), (1, 1, 1), (1.1, 1.2, 1), // 7、7、无、7
        (1, 1, 1.2), (1.1, 1.2, 1), (1, 1.2, 1), (1, 1, 1),    // 2_3、7、11、无
        (1, 1, 1.25), (1.1, 1, 1.25), (1.1, 1.2, 1), (1, 1, 1.2), (1.1, 1.15, 1) // 16、38、7、2_3、27
    ];

    internal static (double Atk, double Hp, double AttackSpeedAdd, double Move) For(int round, string enemy)
    {
        if (enemy is "enemy_9012_acloon" or "enemy_9024_acsgnt" or "enemy_9025_aclts" or
            "enemy_9026_acltm" or "enemy_9038_achest") return (1, 1, 0, 1);
        bool excludeExtra = enemy is "enemy_9016_acstmr" or "enemy_9023_acdums" or
            "enemy_1196_msfyin" or "enemy_1196_msfyin_2" or "enemy_1198_msfshu" or "enemy_1198_msfshu_2" or
            "enemy_1200_msfjin" or "enemy_1200_msfjin_2" or "enemy_1202_msfzhi" or "enemy_1202_msfzhi_2" or
            "enemy_1204_msfhu" or "enemy_1204_msfhu_2" or "enemy_1208_msfji" or "enemy_1208_msfji_2" or
            "enemy_1210_msfden" or "enemy_1210_msfden_2";
        double atk = 1, hp = 1;
        foreach (var effect in Effects.AsSpan(0, round))
        {
            atk *= effect.Atk;
            hp *= effect.Hp;
            if (!excludeExtra) hp *= effect.ExtraHp;
        }
        return (atk, hp, 0, 1);
    }
}
