"""用最小赛季表覆盖新增自选干员与旧目录序号。"""
import unittest
from types import SimpleNamespace

from generate import append_diy


class DiyCatalogTests(unittest.TestCase):
    def test_new_six_stars_append_once_with_first_matching_power(self):
        def power(nation, group=None):
            return {"nationId": nation, "groupId": group, "teamId": None}

        base = {"name": "新增干员", "rarity": "TIER_6", "isNotObtainable": False,
                "mainPower": power("victoria", "tara"), "subPower": [power("yan"), power("victoria")]}
        characters = {
            "char_old": dict(base, name="已有自选"), "char_shop": dict(base, name="商店干员"),
            "char_new": base, "char_support": dict(base, name="新增协防", subPower=None),
            "token_new": base, "char_locked": dict(base, isNotObtainable=True),
            "char_low": dict(base, rarity="TIER_5"),
        }
        bonds = {key: {"name": name, "bondType": "SEASON", "powerIdList": [key]}
                 for key, name in (("yan", "炎"), ("victoria", "维多利亚"))}
        season = {"bondInfoDict": bonds, "charChessDataDict": {"a": {"equipSlotNum": 2}, "b": {"equipSlotNum": 2}},
                  "charShopChessDatas": {"chess_char_5_diy1_a": {"chessLevel": 5, "chessId": "a", "goldenChessId": "b"}}}
        tables = SimpleNamespace(global_data={"bondInfoDict": bonds}, season=season, pool={"char_shop": {}},
                                 table={"character_table": characters}.__getitem__)
        rows = {"已有自选": {"diy": True}, "商店干员": {}}
        extra = {"已有自选": {"charId": "char_old"}}
        for _ in range(2):
            append_diy(rows, extra, tables)
            self.assertEqual(list(rows), ["已有自选", "商店干员", "新增干员", "新增协防"])
        self.assertEqual(rows["已有自选"], {"diy": True})
        self.assertEqual(rows["新增干员"]["coreCovenants"], ["炎"])
        self.assertEqual(rows["新增协防"]["additionalCovenants"], ["协防干员"])
        self.assertTrue(rows["新增干员"]["diy"])
        self.assertEqual(extra["新增干员"]["charId"], "char_new")


if __name__ == "__main__":
    unittest.main()
