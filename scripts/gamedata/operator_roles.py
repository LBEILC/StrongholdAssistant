"""按普通形态和目录默认技能生成定位，保留逐人核对的修正。"""
import argparse
import re
from pathlib import Path

from catalog import strip_rich_text
from generate import save
from source import read


def notes(stats):
    raw = next((t.get("notes", []) for t in stats["talents"] if t["pot"] == 0), [])
    return [text for note in raw if (text := strip_rich_text(note).strip()) and text != "-"]


def talents(profile):
    normal, elite = (notes(profile[key]) for key in ("normalStats", "eliteStats"))
    result = {"normal": normal} if normal or elite else {}
    if elite != normal:
        result["elite"] = elite
    return result


def evidence(sources, pattern):
    for label, text in sources:
        for phrase in re.split(r"[，。；\n](?![^（）\n]*）)", text):
            if re.search(pattern, phrase):
                return f"{label}「{phrase.strip()}」"
    return ""


def classify(op, profile, default_skill):
    traits = op["normal"]["traits"]
    trait_text = [("特质", strip_rich_text(t["traitDescription"])) for t in traits]
    kinds = {t["traitType"] for t in traits}
    variant = profile["skills"][default_skill]["normal"]
    skill = variant["skill"]
    skill_text = [(f"技能《{skill['name']}》", skill["description"])]
    talent_text = [("天赋", text) for text in notes(profile["normalStats"])]
    sources = skill_text + talent_text + trait_text
    job = profile["profession"]
    reasons = {}
    # 只认产生、授予、转化或放大层数的特质，消耗层数增加属性不算。
    stack = evidence(trait_text, r"层数[+＋]|叠层上限[+＋]|临时层数为固定|叠加等同于|获得等同于.+层数")
    if stack or kinds & {"单次叠加", "持续叠加"}:
        reasons["stack"] = f"特质「{trait_text[0][1].strip()}」"
    economy = evidence(trait_text, r"获得.{0,10}(?:件|名|枚|个|资金|刷新)|免费特殊招募|购买价格|售出价格|携带的装备变为精锐")
    if economy and "整备能力" in kinds:
        reasons["economy"] = f"特质「{trait_text[0][1].strip()}」"

    # 系数取本形态的目录默认技能。未达到阈值时，仅将明确的主动伤害段列为候选。
    offensive = job in {"近卫", "狙击", "术师", "特种", "先锋"}
    factor = variant["stats"]["skillFactor"]
    damage = ""
    if offensive:
        if factor >= 1.25:
            damage = f"技能《{skill['name']}》普通形态伤害倍率为 {factor}"
        else:
            hits = re.finditer(r"(?:(?:造成(?:一次|两次)?|发动)(?:相当于)?(?:自身)?(?:攻击力)?|攻击力(?:提高至|提升至))(\d+)%", skill["description"])
            hit = next((m for m in hits if int(m[1]) >= 125), None)
            if hit:
                damage = evidence(skill_text, re.escape(hit[0]))
            else:
                damage = evidence(skill_text, r"发射熔岩|持续发动总计\d+次斩击")
    if damage:
        reasons["damage"] = damage

    if "盾位" in profile["roles"] or job == "重装" and profile["normalStats"]["block"] >= 2:
        reasons["tank"] = f"{profile['subProfession']}为盾位，普通形态阻挡 {profile['normalStats']['block']}"
    elif profile["position"] == "近战" and not damage:
        defense = evidence(skill_text, r"部署后防御力\+|生命值(?:始终)?不会低于1|阻挡数\+")
        if defense:
            reasons["tank"] = defense

    # 只自动收录主动给队友收益、范围削弱和以控制为主体的技能；附带控制交给人工辨别。
    support = evidence(sources, r"(?:友方|周围|身前|整备区|所有【)[^。；]{0,16}(?:干员|单位)[^。；]{0,10}"
                       r"(?:回复\d+点技力|攻击力\+|攻速\+|屏障|再部署时间-|防御力\+)"
                       r"|召唤整备区|干员的当前再部署时间-|(?:范围内|全场)(?:所有)?敌人[^。；]{0,12}"
                       r"(?:防御力-|法术抗性-|脆弱效果)|发射束缚叉枪|所有敌人被停顿")
    if job == "医疗" or "奶位" in profile["roles"] or "特异化" in kinds:
        support = support or evidence(skill_text + talent_text, r"治疗|友方单位|鼓舞|回复.+技力|屏障")
        support = support or f"{profile['subProfession']}承担治疗，默认技能为《{skill['name']}》"
    if support:
        reasons["support"] = support

    order = ["stack", "economy"]
    if job == "重装":
        order.append("tank")
    if job in {"医疗", "辅助"}:
        order.append("support")
    order.extend(["damage", "support", "tank"])
    roles = [r for r in dict.fromkeys(order) if r in reasons][:2]
    basis = "；".join(dict.fromkeys(reasons[r] for r in roles)) or "普通特质、默认技能与天赋未命中定位规则"
    return {"roles": roles, "basis": basis, "manual": False}


def candidates(data, catalog):
    profiles = read(data / "operator_profiles.json")["operators"]
    return {
        op["name"]: (classify(op, profiles[op["name"]], catalog[op["name"]]["defaultSkill"]),
                     talents(profiles[op["name"]]))
        for op in read(data / "operators.json")["operators"]
    }


def generate(data, previous_data):
    extra_path = data / "codex_extra.json"
    extra = read(extra_path)
    path = data / "operator_roles.json"
    reviewed = read(path) if path.exists() else {}
    previous = candidates(previous_data, read(previous_data / "codex_extra.json")["operators"])
    result, changes = {}, []
    for name, (candidate, talent) in candidates(data, extra["operators"]).items():
        old = reviewed.get(name, {})
        result[name] = old if old.get("manual") else candidate
        before = previous[name][0] if old.get("manual") and name in previous else old
        if candidate != before:
            changes.append(f"- {name}：{before.get('roles', [])} → {candidate['roles']}，{candidate['basis']}"
                           + ("（已保留人工结果）" if old.get("manual") else ""))
        entry = extra["operators"][name]
        for key, value in (("roles", result[name]["roles"]), ("talents", talent)):
            if value:
                entry[key] = value
            else:
                entry.pop(key, None)
    save(path, result)
    save(extra_path, extra)
    return changes


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data", type=Path, default=Path("data"))
    parser.add_argument("--previous-data", type=Path, required=True, help="换版前的 data 目录，用于比较人工条目的规则候选")
    args = parser.parse_args()
    for change in generate(args.data, args.previous_data):
        print(change)
