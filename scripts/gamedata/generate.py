"""从固定版本的游戏表更新目录，兼容既有条目顺序和人工补充。"""
import json
import re
from pathlib import Path

import catalog
from source import current, read


def save(path, value, indent=2):
    if not path.exists() or read(path) != value:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(value, ensure_ascii=False, indent=indent) + "\n", encoding="utf-8")


class Tables:
    def __init__(self, source):
        self.source = source
        self.tables = {}
        self.activity = self.table("activity_table")
        self.act, self.version = current(self.activity)
        self.season = self.activity["activity"]["AUTOCHESS"][self.act][self.version]
        self.global_data = self.activity["autoChessData"]
        self.shops = {s["charId"]: s for s in self.season["charShopChessDatas"].values() if s["charId"]}
        self.pool = {cid: s for cid, s in self.shops.items() if not s["isHidden"] and s["chessType"] != "DIY"}

    def table(self, name):
        if name not in self.tables:
            self.tables[name] = read(self.source / "excel" / (name + ".json"))
        return self.tables[name]

    def options(self, cid):
        shop = self.shops.get(cid, {})
        base = shop.get("tmplId") or cid
        char = (self.table("char_patch_table")["patchChars"][base] if base != cid
                else self.table("character_table")[cid])
        skills = [{"id": s["skillId"], "name": self.table("skill_table")[s["skillId"]]["levels"][0]["name"]}
                  for s in char["skills"]]
        modules = [{"id": k, "name": m["uniEquipName"]} for k, m in self.table("uniequip_table")["equipDict"].items()
                   if m["charId"] == base and m["type"] != "INITIAL"]
        skins = [{"id": k, "name": s["displaySkin"]["skinName"] or ("精英化二" if k.endswith("#2") else "默认服装")}
                 for k, s in sorted(((k, s) for k, s in self.table("skin_table")["charSkins"].items() if s["charId"] == cid),
                                    key=lambda pair: (pair[1]["displaySkin"].get("getTime") or 0, pair[0]))]
        return {"skills": skills, "modules": modules, "skins": skins,
                "defaultSkill": skills[shop.get("defaultSkillIndex", -1)]["id"] if skills else None,
                "defaultModule": shop.get("defaultUniEquipId") or (modules[0]["id"] if modules else None)}


def index(rows, key):
    return {r[key]: r for r in rows}


def update_fields(previous, old, new, label, conflicts):
    # 只应用上游实际改动的字段。上游和人工同时改过同一值时留给维护者复核。
    result = previous.copy()
    for field, value in new.items():
        key = f"{label}.{field}"
        if field not in result:
            result[field] = value
        elif result[field] == value or (field in old and value == old[field]):
            continue
        elif field not in old:
            conflicts.append(f"- {key}：保留人工值 {result[field]}；上游新增 {value}。")
        elif isinstance(value, dict) and isinstance(result[field], dict):
            result[field] = update_fields(result[field], old[field], value, key, conflicts)
        elif isinstance(value, list) and value and all(isinstance(v, dict) and "id" in v for v in value):
            entries = index(result[field], "id")
            prior = index(old[field], "id")
            current = index(value, "id")
            for rid in prior.keys() - current.keys():
                entries.pop(rid, None)
            # 新编号统一追加，已有条目的顺序由产品目录决定。
            additions = {rid: entries.pop(rid) for rid in current if rid not in prior and rid in entries}
            for rid, row in current.items():
                entries[rid] = update_fields(entries.get(rid, additions.get(rid, {})), prior.get(rid, {}), row, key + "/" + rid, conflicts)
            result[field] = list(entries.values())
        elif result[field] == old[field]:
            result[field] = value
        else:
            conflicts.append(f"- {key}：保留人工值 {result[field]}；上游 {old[field]} → {value}。")
    return result


def core(t):
    s, g = t.season, t.global_data
    handbook = t.table("enemy_handbook_table")
    operators = {}
    ids = {}
    for op in catalog.process_operators(t.table("character_table"), s, g["bondInfoDict"]):
        cid = op.pop("_charId")
        if cid == "char_618_acrbot":
            op.update(name="暴躁铁皮", iconPath="")
            op.pop("requiredStrategyId", None)
        if cid == "char_616_pithst":
            op["name"] = "Pith（优等生）"
        operators.setdefault(op["name"], op)
        ids[op["name"]] = cid
    return {
        "operators": operators,
        "covenants": index(catalog.process_covenants(s["bondInfoDict"], g["bondInfoDict"]), "name"),
        "equipment": index(catalog.process_equipment(s), "name"),
        "strategies": index(catalog.build_strategies(t.activity, s), "id"),
        "bosses": index(catalog.process_bosses(handbook, s, g["bossInfoDict"]), "enemyId"),
        "enemy_types": catalog.process_enemy_types(s, g["enemyTypeDatas"], catalog.build_enemy_name_map(handbook)),
        "jobs": catalog.build_job_change_equipment_map(s, g["bondInfoDict"]), "ids": ids,
    }


def append_diy(rows, extra, tables):
    # 角色表也含 TIER_6 召唤物。保留所有已编目的编号（包括赠送、曾出池和同名异形态）。
    known = {entry["charId"] for entry in extra.values()} | tables.pool.keys()
    bonds = {power: bond["name"] for bid in tables.season["bondInfoDict"]
             if (bond := tables.global_data["bondInfoDict"][bid])["bondType"] == "SEASON"
             for power in bond["powerIdList"]}
    for cid, char in tables.table("character_table").items():
        if cid in known or not cid.startswith("char_") or char["isNotObtainable"] or char["rarity"] != "TIER_6":
            continue
        name = char["name"]
        if name in rows:
            raise ValueError(f"新自选干员 {cid} 与目录中的「{name}」同名，请先区分产品名")
        # 每个势力只取最具体的归属，按主势力、各次势力的次序取首个赛季盟约。
        powers = (p["teamId"] or p["groupId"] or p["nationId"]
                  for p in [char["mainPower"], *(char["subPower"] or [])])
        core_bond = next((bonds[p] for p in powers if p in bonds), None)
        slot = tables.season["charShopChessDatas"]["chess_char_5_diy1_a"]
        chess = tables.season["charChessDataDict"]
        rows[name] = {"name": name, "iconPath": f"icons/operators/{name}.png", "tier": slot["chessLevel"],
                      "diy": True, "coreCovenants": [core_bond] if core_bond else [],
                      "additionalCovenants": [] if core_bond else ["协防干员"],
                      "normal": {"traits": []}, "elite": {"traits": []}}
        extra[name] = {"charId": cid, "equipSlots": {"normal": chess[slot["chessId"]]["equipSlotNum"],
                                                     "elite": chess[slot["goldenChessId"]]["equipSlotNum"]}}


def generate_core(data, before, after):
    old, new = core(before), core(after)
    extra = read(data / "codex_extra.json")
    for name, cid in new["ids"].items():
        extra["operators"].setdefault(name, {})["charId"] = cid
    conflicts = []
    for group, key in [("operators", "name"), ("equipment", "name"), ("covenants", "name"),
                       ("strategies", "id"), ("bosses", "enemyId")]:
        path = data / (group + ".json")
        doc = read(path)
        rows = index(doc[group], key)
        for ident, row in new[group].items():
            # 新版 unlockDesc 可能只有条件类型；同类型的次数、盟约各异，按策略保留已知中文。
            if group == "strategies" and re.fullmatch(r"AutoChess[A-Za-z0-9_]+", row["unlockRequirement"]):
                row = {**row, "unlockRequirement": rows.get(ident, {}).get("unlockRequirement", "")}
            if group == "operators":
                cid = new["ids"][ident]
                if cid in after.pool and cid not in before.pool:
                    # 已有自选或出池干员转入常规商店时，沿用原序号，使用新棋子的阶数、盟约和特质。
                    current = rows.setdefault(ident, {})
                    for field in ("diy", "obtain", "inShopPool", "requiredStrategyId"):
                        current.pop(field, None)
                    current.update(row)
                    continue
            rows[ident] = update_fields(rows.get(ident, {}), old[group].get(ident, {}), row, f"{group}/{ident}", conflicts)
            if group == "operators":
                previous = old[group].get(ident, {})
                old_bonds = previous.get("coreCovenants", []) + previous.get("additionalCovenants", [])
                current_bonds = row["coreCovenants"] + row["additionalCovenants"]
                history = list(dict.fromkeys(rows[ident].get("previousCovenants", []) + old_bonds))
                if removed := [b for b in history if b not in current_bonds]:
                    rows[ident]["previousCovenants"] = removed
                else:
                    rows[ident].pop("previousCovenants", None)
                shop = after.shops.get(new["ids"][ident], {})
                for variant, chess_key in (("normal", "chessId"), ("elite", "goldenChessId")):
                    chess = after.season["charChessDataDict"].get(shop.get(chess_key))
                    for trait in rows[ident][variant]["traits"]:
                        if chess and "{showtag_" in trait["traitDescription"]:
                            trait["traitDescription"] = catalog.strip_rich_text(chess["desc"])
                if rows[ident].pop("inShopPool", None) is False and rows[ident].get("obtain") == "已出商店卡池":
                    rows[ident].pop("obtain")
        for ident in old[group].keys() - new[group].keys():
            if ident not in rows:
                continue
            if group == "operators":
                rows[ident]["inShopPool"] = False
                rows[ident].setdefault("obtain", "已出商店卡池")
            else:
                del rows[ident]
        if group == "operators":
            append_diy(rows, extra["operators"], after)
        doc[group] = list(rows.values())
        if group == "strategies":
            doc["season"] = after.act + "/" + after.version
        if group == "covenants":
            jobs = doc["jobChangeEquipmentToCovenant"]
            for n in old["jobs"].keys() - new["jobs"].keys():
                jobs.pop(n, None)
            jobs.update({n: v for n, v in new["jobs"].items() if v != old["jobs"].get(n)})
        if group == "equipment":
            doc["manualJobChangeEquipments"] = [n for n in doc["manualJobChangeEquipments"] if n in new["jobs"]]
            doc["manualJobChangeEquipments"].extend(n for n in new["jobs"] if n not in old["jobs"] and n not in doc["manualJobChangeEquipments"])
        save(path, doc)
    save(data / "enemy_types.json", {"types": new["enemy_types"]})
    maps_path = data / "garrison_maps.json"
    maps = read(maps_path)
    removed = ({k.removeprefix(before.act + "_") for k in before.season["stageDatasDict"]} -
               {k.removeprefix(after.act + "_") for k in after.season["stageDatasDict"]})
    maps["maps"] = [m for m in maps["maps"] if m["id"] not in removed]
    save(maps_path, maps)
    save(data / "covenant_ids.json", {b["name"]: k.removesuffix("Ship") for k, b in after.season["bondInfoDict"].items()})
    retired = {op["name"] for op in read(data / "operators.json")["operators"] if op.get("inShopPool") is False}
    for name, entry in extra["operators"].items():
        cid = entry["charId"]
        if name in retired or cid not in after.table("character_table"):
            continue
        old_options = before.options(cid) if cid in before.table("character_table") else {}
        extra["operators"][name] = update_fields(entry, old_options, after.options(cid), f"codex_extra/{name}", conflicts)
    save(data / "codex_extra.json", extra)
    return conflicts
