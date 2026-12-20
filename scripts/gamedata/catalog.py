# 来源：bingyunhe/asp-assistant-arknights 的 data/fetch_spdatabase.py 和 fetch_strategies.py。
# Modified for ASP Assistant Regulation on 2026-11-10; see NOTICE.
# Modified for ASP Assistant Arknights on 2026-11-10; see NOTICE.
# Apache-2.0。本项目裁出纯数据转换，赛季由调用方传入。
import re
from typing import Optional

SP_CHAR_REDIRECT = {
    "char_601_cguard": "预备干员-近卫(卫戍协议)",
    "char_607_cspec": "预备干员-特种(卫戍协议)",
    "char_600_cpione": "预备干员-先锋(卫戍协议)",
    "char_605_cmedic": "预备干员-医疗(卫戍协议)",
    "char_604_ccast": "预备干员-术师(卫戍协议)",
    "char_603_csnipe": "预备干员-狙击(卫戍协议)",
    "char_602_cdfend": "预备干员-重装(卫戍协议)",
    "char_606_csuppo": "预备干员-辅助(卫戍协议)",
    "char_612_accast": "Pith(卫戍协议)",
    "char_614_acsupo": "Raidian(卫戍协议)",
    "char_609_acguad": "Sharp(卫戍协议)",
    "char_610_acfend": "Mechanist(卫戍协议)",
    "char_611_acnipe": "Stormeye(卫戍协议)",
    "char_615_acspec": "Misery(卫戍协议)",
    "char_608_acpion": "郁金香(卫戍协议)",
    "char_613_acmedc": "Touch(卫戍协议)",
}


BOND_BAN: set[str] = set()


def strip_rich_text(text: str) -> str:
    return re.sub(r'<[@$][^>]*>|</>', '', text).replace('\\n', '\n')


def build_traits(chess_entry: dict, garrison_dict: dict) -> list[dict]:
    """从棋子条目构建特质列表（只保留第一条）"""
    for gar_id in chess_entry.get("garrisonIds", []):
        gar = garrison_dict.get(gar_id)
        if gar:
            trait = {
                "traitType": gar["eventTypeDesc"],
                "traitDescription": strip_rich_text(gar["garrisonDesc"]),
            }
            if gar["eventType"] == "SERVER_GAIN" and gar["effectType"] == "SERVER_POOL_EQUIP":
                params = {b["key"]: b for b in gar["blackboard"]}
                trait["equipmentDraw"] = {"pool": params["pool"]["valueStr"], "count": int(params["count"]["value"])}
            return [trait]
    return []


def classify_bonds(chess_entry: dict, bond_info_dict: dict) -> tuple[list[str], list[str]]:
    """分类盟约为核心盟约列表和附加盟约列表"""
    core_covenants = []
    additional_covenants = []

    for bond_id in chess_entry.get("bondIds", []):
        bond = bond_info_dict.get(bond_id)
        if not bond:
            continue
        bond_name = bond["name"]
        bond_type = bond["bondType"]

        if bond_type == "SEASON":
            core_covenants.append(bond_name)
        elif bond_type == "REGULAR" and bond_name not in BOND_BAN:
            additional_covenants.append(bond_name)

    return core_covenants, additional_covenants


def process_operators(
    char_table: dict,
    season_data: dict,
    bond_info_dict: dict,
) -> list[dict]:
    """处理干员数据，返回匹配 C# 模型的列表"""
    char_chess_dict = season_data["charChessDataDict"]
    char_shop_dict = season_data["charShopChessDatas"]
    garrison_dict = season_data["garrisonDataDict"]

    operators = []

    for chess_id, chess in char_chess_dict.items():
        # 只处理有升级路径的非 diy 棋子（即基础版本）
        if "diy" in chess_id or not chess.get("upgradeChessId"):
            continue

        shop_entry = char_shop_dict.get(chess_id)
        if not shop_entry:
            continue
        strategy_id = "band_mech" if shop_entry["charId"] == "char_618_acrbot" else ""
        if shop_entry["isHidden"] and not strategy_id:
            continue

        char_id = shop_entry["charId"]
        tier = shop_entry["chessLevel"]

        # 获取干员名称
        if char_id in SP_CHAR_REDIRECT:
            name = SP_CHAR_REDIRECT[char_id]
        else:
            char_raw = char_table.get(char_id, {})
            name = char_raw.get("name", char_id)

        # 盟约分类
        core_covenants, additional_covenants = classify_bonds(chess, bond_info_dict)

        # 普通版本特质
        normal_traits = build_traits(chess, garrison_dict)

        # 精锐版本特质
        upgrade_id = chess["upgradeChessId"]
        upgrade_chess = char_chess_dict.get(upgrade_id)
        elite_traits = build_traits(upgrade_chess, garrison_dict) if upgrade_chess else []

        operator = {
            "name": name,
            "iconPath": f"icons/operators/{name}.png",
            "_charId": char_id,
            "tier": tier,
            "coreCovenants": core_covenants,
            "additionalCovenants": additional_covenants,
            "normal": {
                "traits": normal_traits,
            },
            "elite": {
                "traits": elite_traits,
            },
        }
        if strategy_id:
            operator["requiredStrategyId"] = strategy_id
        operators.append(operator)

    return operators


# ── 装备处理 ──────────────────────────────────────────────────────────────────

def process_equipment(season_data: dict) -> list[dict]:
    """处理装备数据，返回匹配 C# 模型的列表"""
    trap_chess_dict = season_data["trapChessDataDict"]
    trap_shop_dict = season_data["trapShopChessDatas"]
    effect_info_dict = season_data["effectInfoDataDict"]

    equipment_list = []

    for item_id, shop_entry in trap_shop_dict.items():
        if shop_entry.get("itemType") != "EQUIP":
            continue

        tier = shop_entry["itemLevel"]
        golden_item_id = shop_entry.get("goldenItemId")

        # 普通版本
        normal_chess = trap_chess_dict.get(item_id)
        if not normal_chess:
            continue

        normal_effect_id = normal_chess.get("effectId")
        normal_effect = effect_info_dict.get(normal_effect_id, {}) if normal_effect_id else {}
        name = normal_effect.get("effectName", item_id)
        normal_desc = strip_rich_text(normal_effect.get("effectDesc", ""))

        # 精锐（金色）版本
        elite_desc = ""
        if golden_item_id:
            golden_chess = trap_chess_dict.get(golden_item_id)
            if golden_chess:
                golden_effect_id = golden_chess.get("effectId")
                golden_effect = effect_info_dict.get(golden_effect_id, {}) if golden_effect_id else {}
                elite_desc = strip_rich_text(golden_effect.get("effectDesc", ""))

        equip = {
            "name": name,
            "iconPath": f"icons/equipment/{name}.png",
            "tier": tier,
            "normal": {
                "effectDescription": normal_desc,
            },
            "elite": {
                "effectDescription": elite_desc,
            },
        }
        equipment_list.append(equip)

    return equipment_list


# ── 盟约（激活阈值 + 转职装备映射）────────────────────────────────────────────

def process_covenants(
    season_bond_dict: dict,
    global_bond_dict: dict,
) -> list[dict]:
    """
    输出每个盟约的：name、bondType（SEASON/REGULAR）、activateCount。
    数据源：
      - 激活阈值来自当前赛季的 bondInfoDict（含 activeCount/activeParamList 等字段）
      - bondType 通过 bondId 跨表查 global bondInfoDict（autoChessData.bondInfoDict）
    阈值缺失时写入 null，便于在 covenants.user.json 中手动补齐。
    """
    covenants: list[dict] = []

    for bond_id, season_bond in season_bond_dict.items():
        name = (season_bond.get("name") or "").strip()
        if not name or name in BOND_BAN:
            continue

        active_count: Optional[int] = None
        if isinstance(season_bond.get("activeCount"), int):
            active_count = season_bond["activeCount"]
        elif season_bond.get("activeParamList"):
            try:
                active_count = int(season_bond["activeParamList"][0])
            except (ValueError, TypeError, IndexError):
                active_count = None

        if active_count is None:
            print(f"  [WARN] 盟约 {name} ({bond_id}) 无法解析 activeCount，"
                  f"请在 covenants.user.json 中手动补齐")

        global_bond = global_bond_dict.get(bond_id) or {}
        bond_type = global_bond.get("bondType") or "REGULAR"

        covenants.append({
            "name":          name,
            "bondType":      bond_type,
            "activateCount": active_count,
            "hasLayers":     not season_bond.get("noStack", False),
        })

    # 以 SEASON 在前、REGULAR 在后；同类内按 name 排序，保证 diff 稳定
    covenants.sort(key=lambda c: (0 if c["bondType"] == "SEASON" else 1, c["name"]))
    return covenants


def build_job_change_equipment_map(
    season_data: dict,
    bond_info_dict: dict,
) -> dict[str, str]:
    """从棋子的 giveBondId 构建装备 → 核心或附加盟约映射。"""
    result: dict[str, str] = {}
    for item_id, shop_entry in season_data["trapShopChessDatas"].items():
        if shop_entry["itemType"] != "EQUIP":
            continue
        chess = season_data["trapChessDataDict"][item_id]
        if not chess["giveBondId"]:
            continue
        bond = bond_info_dict[chess["giveBondId"]]
        effect = season_data["effectInfoDataDict"][chess["effectId"]]
        result[effect["effectName"]] = bond["name"]

    return result


def process_enemy_types(season_data: dict, type_metadata: dict, enemy_name_map: dict[str, str]) -> dict:
    """
    从赛季数据的 specialEnemyInfoDict 中提取特训敌人类型信息。

    返回 dict keyed by typeCode，每条记录包含：
      - typeCode / typeName
      - firstHalfVariants: isInFirstHalf=True 的代表敌人列表（iconPath 已填充）
      - secondHalfVariants: isInFirstHalf=False 的代表敌人列表
    """
    spec_dict: dict = season_data["specialEnemyInfoDict"]
    if not spec_dict:
        raise ValueError("赛季特训敌人列表为空，停止更新")

    types: dict[str, dict] = {}

    def pick_enemy_name(enemy_id: str, e: dict) -> str:
        mapped_name = enemy_name_map.get(enemy_id)
        if mapped_name:
            return mapped_name

        # 不同版本的敌人表使用过多个名称字段。
        for key in ("enemyName", "name", "displayName", "enemyDisplayName"):
            value = e.get(key)
            if isinstance(value, str) and value.strip():
                return value.strip()

        # 部分版本的敌人资料在子对象里。
        for node_key in ("enemyData", "enemy", "enemyInfo"):
            node = e.get(node_key)
            if not isinstance(node, dict):
                continue
            for key in ("enemyName", "name", "displayName"):
                value = node.get(key)
                if isinstance(value, str) and value.strip():
                    return value.strip()

        return ""

    for enemy_id, entry in spec_dict.items():
        type_code: str = entry["type"]
        if type_code not in type_metadata:
            raise ValueError(f"未知特训类型 {type_code}：enemyTypeDatas 中缺少类型资料，停止更新")
        full_name = type_metadata[type_code]["name"]
        type_name = full_name.removeprefix("特训敌人·").strip()
        if not full_name.startswith("特训敌人·") or not type_name:
            raise ValueError(f"特训类型 {type_code} 的中文名称无效：{full_name!r}")
        is_first_half: bool = entry["isInFirstHalf"]
        weight: int = entry["randomWeight"]

        if type_code not in types:
            types[type_code] = {
                "typeCode":     type_code,
                "typeName":     type_name,
                "typeIconPath": f"icons/enemy_types/{type_code}.png",
                "firstHalfVariants":  [],
                "secondHalfVariants": [],
            }

        variant = {
            "specialEnemyId": enemy_id,
            "enemyName":       pick_enemy_name(enemy_id, entry),
            "iconPath":        f"icons/enemies/{enemy_id}.png",
            "weight":          weight,
        }

        if is_first_half:
            types[type_code]["firstHalfVariants"].append(variant)
        else:
            types[type_code]["secondHalfVariants"].append(variant)

    # 按 weight 降序排列，最常见的放前面
    for t in types.values():
        t["firstHalfVariants"].sort(key=lambda v: -v["weight"])
        t["secondHalfVariants"].sort(key=lambda v: -v["weight"])

    return dict(sorted(types.items(), key=lambda item: type_metadata[item[0]]["sortId"]))


BOSS_EXTRA_ALIASES: dict[str, list[str]] = {
    "enemy_9032_aclionk": ["帝国余晖"],
}


def process_bosses(handbook_data: dict, season_data: dict, boss_metadata: dict) -> list[dict]:
    """
    按赛季首领池和 sortId 选取图鉴资料，同名强化形态只保留一条。
    enemyId 用于战斗头像，handbookEnemyId 用于图鉴；两者可能不同。
    """
    enemy_data: dict = handbook_data["enemyData"]
    pool = season_data["bossInfoDict"]
    if not pool:
        raise ValueError("赛季首领池为空，停止更新")
    bosses = []
    seen_names: set[str] = set()

    for boss in sorted(pool.values(), key=lambda entry: entry["sortId"]):
        boss_id = boss["bossId"]
        if boss_id not in boss_metadata:
            raise ValueError(f"首领 {boss_id} 缺少全局映射，停止更新")
        metadata = boss_metadata[boss_id]
        enemy_id = metadata["enemyId"]
        handbook_id = metadata["handbookEnemyId"]
        if handbook_id not in enemy_data:
            raise ValueError(f"首领 {boss_id} 的图鉴 {handbook_id} 未收录，停止更新")
        entry = enemy_data[handbook_id]
        name: str = entry["name"].strip()
        if not name:
            raise ValueError(f"首领 {boss_id} 的图鉴名称为空，停止更新")
        if name in seen_names:
            continue
        seen_names.add(name)

        ability_list = [
            a["text"]
            for a in (entry.get("abilityList") or [])
            if a.get("text")
        ]
        damage_types = entry.get("damageType") or []

        row = {
            "enemyId": enemy_id,
            "enemyIndex": entry.get("enemyIndex") or "",
            "name": name,
            "aliases": [],
            "description": entry.get("description"),
            "attackType": entry.get("attackType"),
            "damageTypes": damage_types,
            "abilityList": ability_list,
            "iconPath": f"icons/bosses/{enemy_id}.png",
        }
        extras = BOSS_EXTRA_ALIASES.get(enemy_id)
        if extras:
            for a in extras:
                if a not in row["aliases"]:
                    row["aliases"].append(a)
        bosses.append(row)

    return bosses


def build_enemy_name_map(handbook_data: dict) -> dict[str, str]:
    """从 enemy_handbook_table.json 构建 enemyId -> 中文名 映射。"""
    enemy_data: dict = handbook_data.get("enemyData", {})
    name_map: dict[str, str] = {}
    for enemy_id, entry in enemy_data.items():
        if not enemy_id or not entry:
            continue
        name = (entry.get("name") or "").strip()
        if name:
            name_map[enemy_id] = name
    return name_map


def build_strategies(activity: dict, season: dict) -> list[dict]:
    bands = activity['autoChessData']['bandDataDict']
    strategies = []
    for entry in sorted(season['bandDataListDict'].values(), key=lambda b: b['sortId']):
        band = bands[entry['bandId']]
        description = strip_rich_text(entry['bandDesc'])
        title, effect = description.split('\n', 1)
        if not re.fullmatch(r'【.+】', title) or not effect.strip():
            raise ValueError(f"策略描述格式异常：{entry['bandId']}")
        strategies.append({
            'id': entry['bandId'],
            'name': title[1:-1],
            'initiator': band['bandName'],
            'iconPath': f"icons/strategies/{entry['bandId']}.png",
            'description': effect.strip(),
            'unlockRequirement': band['unlockDesc'] or '',
            'initialHp': entry['totalHp'],
            'inactiveModes': entry['inactiveModeIdList'],
        })
    if not strategies:
        raise ValueError('当前赛季策略池为空')
    return strategies
