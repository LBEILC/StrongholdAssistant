"""核对模板包的实际记录，只补当前版本新增或仍然缺少的资源。"""
import gzip
import hashlib
import json
import re
import shutil
import struct
import subprocess
import sys
from pathlib import Path
from urllib.parse import quote
from urllib.request import urlopen

from generate import save
from source import read


def template_keys(path):
    data = gzip.decompress(path.read_bytes())
    if data[:8] != b"SPRT0004":
        raise ValueError(f"未知的模板包格式：{path.name}")
    count = struct.unpack_from("<I", data, 14)[0]
    pos = 18
    keys = set()
    for _ in range(count):
        labels = []
        for _ in range(2):
            size, = struct.unpack_from("<H", data, pos)
            labels.append(data[pos + 2:pos + 2 + size].decode())
            pos += 2 + size
        tier, width, height = struct.unpack_from("<3H", data, pos)
        pos += 14 + width * height * 4
        keys.add((*labels, tier))
    return keys


def filename(name):
    if not name or re.search(r'[<>:"/\\|?*\x00-\x1f]', name) or name.endswith((".", " ")):
        raise ValueError(f"素材文件名无效：{name}")
    return name


def cache_picture(url, cached):
    from PIL import Image
    cached.parent.mkdir(parents=True, exist_ok=True)
    if not cached.exists():
        with urlopen(url, timeout=30) as response:
            blob = response.read()
        from io import BytesIO
        with Image.open(BytesIO(blob)) as image:
            image.verify()
        cached.write_bytes(blob)


def picture(url, cached, dest, size=None):
    from PIL import Image
    cache_picture(url, cached)
    dest.parent.mkdir(parents=True, exist_ok=True)
    with Image.open(cached) as image:
        image = image.convert("RGBA")
        if size:
            image = image.resize((size, size), Image.Resampling.LANCZOS)
        image.save(dest, **({"lossless": True} if dest.suffix == ".webp" else {}))


def roster_feature(source, kind):
    from PIL import Image
    with Image.open(source) as im:
        image = im.convert("RGBA")
    if kind == "skins":
        # 物资卡面已标定为宽 136、居中、向下取 14 像素，再截取识别器的 (3,30,106,110)。
        image = image.resize((136, 272), Image.Resampling.LANCZOS).crop((15, 44, 121, 154))
    base = Image.new("RGB", image.size, "white" if kind == "skins" else "black")
    base.paste(image, mask=image.getchannel("A"))
    gray = base.convert("L", (.2126, .7152, .0722, 0))
    if kind == "modules":
        gray = gray.crop(gray.point(lambda p: 255 if p > .32 * 255 else 0).getbbox())
    return list(gray.resize((24, 24), Image.Resampling.LANCZOS).tobytes())


def render(root, stage, cache, wanted, summon, actions):
    data = stage / "data"
    kind = "summon" if summon else "sprite"
    pack = data / (kind + "-templates.bin.gz")
    folder = stage / ("render-" + kind)
    renderer = root / "scripts/sprite-render"
    if not (renderer / "node_modules/@napi-rs/canvas/package.json").exists():
        dep = subprocess.run(["npm.cmd", "ci", "--prefix", renderer, "--no-audit", "--no-fund"],
                             capture_output=True, encoding="utf-8", errors="replace")
        if dep.returncode:
            actions.append(f"- 渲染依赖未就绪：{dep.stderr[-300:]}")
            return
    cmd = ["node", renderer / "render.cjs", "--data", data, "--out", folder,
           "--assets-cache", cache, "--names", ",".join(wanted)]
    if summon:
        cmd.append("--summons")
    proc = subprocess.run(cmd, capture_output=True, encoding="utf-8", errors="replace")
    manifest_path = folder / "manifest.json"
    if not manifest_path.is_file():
        actions.append(f"- {kind} 渲染失败：{proc.stderr[-500:]}")
        return
    manifest = read(manifest_path)
    operators = []
    for name, (tier, keys, template_name) in wanted.items():
        op = manifest["operators"].get(name)
        if not op:
            actions.append(f"- {name}：{manifest.get('errors', {}).get(name, '缺少渲染记录')}")
            continue
        op["records"] = [r for r in op["records"] if summon or r["skinId"] in keys]
        if op["records"]:
            operators.append({"name": name, "tier": tier, "templateName": template_name})
    if not operators:
        return
    save(manifest_path, manifest)
    selection = folder / "selection.json"
    save(selection, {"operators": operators})
    result = folder / "templates.gz"
    proc = subprocess.run([sys.executable, root / "scripts/generate-sprite-templates.py", "--rendered", folder,
                           "--operators", selection, "--output", result, "--append", pack, "--skin-frames", "1"],
                          capture_output=True, encoding="utf-8", errors="replace")
    if proc.returncode:
        actions.append(f"- {kind} 打包失败：{proc.stderr[-500:]}")
    else:
        result.replace(pack)
        actions.append(f"- 已补 {kind} 模板：{'、'.join(o['name'] for o in operators)}。")


def review(root, stage, old, new, cache, render_assets, write_images=False):
    data = stage / "data"
    extra = read(data / "codex_extra.json")["operators"]
    sprite_file = data / "sprite-templates.bin.gz"
    summon_file = data / "summon-templates.bin.gz"
    sprites, summons = template_keys(sprite_file), template_keys(summon_file)
    pending, actions = [], []
    image_cache = cache / "assets"
    public = Path("src/ui/public/assets/data")
    raw = "https://raw.githubusercontent.com/yuanyan3060/ArknightsGameResource/main/"
    want, want_summons = {}, {}
    skins = new.table("skin_table")["charSkins"]
    prior_skins = old.table("skin_table")["charSkins"]
    mapping = read(data / "skin_avatar_map.json")
    roster = read(data / "roster_templates.json")
    roster_updated = False
    def mirror(icon, kind):
        preview = public / kind / icon.name
        if (root / preview).is_file() and (root / preview).read_bytes() == icon.read_bytes():
            return
        (stage / preview).parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(icon, stage / preview)

    def obtain(label, url, source, dest, size, enabled):
        if dest.is_file() or (root / dest.relative_to(stage)).is_file():
            return
        if enabled and write_images:
            try:
                picture(url, image_cache / source, dest, size)
                actions.append(f"- 已补 {label}。")
                return
            except (OSError, ImportError, ValueError) as error:
                pending.append(f"- {label}：{error}")
        else:
            pending.append(f"- {label}（{dest.name}）。")

    for op in read(data / "operators.json")["operators"]:
        name = filename(op["name"])
        cid = filename(extra[name]["charId"])
        entering = cid in new.pool and cid not in old.pool
        if op.get("inShopPool") is False:
            continue
        for kind, label in (("skills", "技能"), ("modules", "模组")):
            for option in extra[name].get(kind, []):
                icon = filename(option["id"]) + ".webp"
                dest = data / kind / icon
                if dest.is_file():
                    if write_images and op.get("diy"):
                        mirror(dest, kind)
                    if write_images and option["id"] not in roster[kind]:
                        roster[kind][option["id"]] = roster_feature(dest, kind)
                        roster_updated = True
                    continue
                if (root / public / kind / icon).is_file():
                    continue
                oid = option["id"]
                if kind == "skills":
                    image_id = new.table("skill_table")[oid].get("iconId") or oid
                    source = "char_skill/" + filename(image_id) + ".png"
                else:
                    image_id = new.table("uniequip_table")["equipDict"][oid]["typeIcon"]
                    source = "uniequip/type/icon/" + filename(image_id) + ".png"
                obtain(f"{name} {option['name']} {label}图标", "https://web.hycdn.cn/arknights/game/assets/" + quote(source),
                       source, dest, None, True)
                if dest.is_file():
                    mirror(dest, kind)
                    roster[kind][oid] = roster_feature(dest, kind)
                    roster_updated = True
        key = cid if name == "Pith" and cid == "char_509_acast" else name
        missing = set()
        if (key, "default", op["tier"]) not in sprites:
            missing.add("default")
        for skin in extra[name].get("skins", []):
            sid = skin["id"]
            if "@" in sid and (key, sid, op["tier"]) not in sprites:
                missing.add(sid)
        if missing:
            want[name] = (op["tier"], missing, key)
        # 自选干员不参加 Ban 位头像识别；界面皮肤仍照常更新。
        ban_candidate = not op.get("obtain") and not op.get("diy")
        for sid, skin in skins.items():
            if skin["charId"] != cid:
                continue
            avatar = filename(skin["avatarId"]) + ".png" if skin.get("avatarId") else None
            if not avatar:
                continue
            enable = op.get("diy") or entering or sid not in prior_skins
            if sid not in roster["skins"]:
                if write_images and skin.get("portraitId"):
                    portrait = filename(skin["portraitId"]) + ".png"
                    source = image_cache / "portrait" / portrait
                    try:
                        cache_picture(raw + "portrait/" + quote(portrait), source)
                        roster["skins"][sid] = roster_feature(source, "skins")
                        roster_updated = True
                    except (OSError, ValueError, ImportError) as error:
                        pending.append(f"- {name} {sid} 物资调配页半身图：{error}")
                else:
                    pending.append(f"- {name} {sid}：补 roster_templates.json 的物资调配页半身图特征。")
            url = raw + "avatar/" + quote(avatar)
            dest = data / "operator_avatars" / name / avatar
            if enable or not (data / "skins" / (filename(sid) + ".webp")).exists():
                obtain(name + " " + sid + " 皮肤头像", url, "avatar/" + avatar,
                       data / "skins" / (filename(sid) + ".webp"), 96, enable)
            if ban_candidate:
                obtain(name + " 头像模板", url, "avatar/" + avatar, dest, 128, enable)
                if dest.exists() and enable:
                    mapping[avatar] = name
                if skin["avatarId"] == cid:
                    obtain(name + " 默认头像模板", url, "avatar/" + avatar,
                           data / "operator_avatars" / (name + ".png"), 128, enable)
            if (ban_candidate or op.get("diy")) and skin["avatarId"] == cid:
                icon = data / "operator_icons" / (name + ".webp")
                has_preview = (root / public / "operators" / icon.name).is_file()
                if not has_preview:
                    obtain(name + " 界面头像", url, "avatar/" + avatar, icon, 128, enable)
                if write_images and icon.is_file() and (op.get("diy") or not has_preview):
                    mirror(icon, "operators")
    save(data / "skin_avatar_map.json", mapping)
    if roster_updated:
        (data / "roster_templates.json").write_text(json.dumps(roster, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    for item in read(data / "summons.json")["summons"]:
        cid = filename(item["charId"])
        if (cid, "default", 0) not in summons:
            want_summons[cid] = (0, {"default"}, cid)
    for enemy in read(data / "enemies.json"):
        eid = filename(enemy["id"])
        obtain(enemy["name"] + " 敌人图标", raw + "enemy/" + quote(eid) + ".png", "enemy/" + eid + ".png",
               stage / public / "enemies" / (eid + ".webp"), 128, True)
    features = read(data / "strategy_portraits.json")
    strategy_icons = stage / "strategy-icons"
    for strategy in read(data / "strategies.json")["strategies"]:
        sid = filename(strategy["id"])
        image = filename("卫戍协议：盟约_策略发起人_" + strategy["initiator"] + ".png")
        md5 = hashlib.md5(image.encode()).hexdigest()
        obtain(strategy["name"] + " 策略图标", f"https://media.prts.wiki/{md5[0]}/{md5[:2]}/{quote(image)}",
               "strategies/" + sid + ".png", stage / public / "strategies" / (sid + ".webp"), 128, True)
        changed = old.global_data["bandDataDict"].get(sid, {}).get("bandName") != strategy["initiator"]
        if sid not in features or changed:
            if write_images:
                try:
                    # 复用产品已有的圆内灰度提取器，临时目录只放本次需计算的图标。
                    picture(f"https://media.prts.wiki/{md5[0]}/{md5[:2]}/{quote(image)}",
                            image_cache / "strategy-sources" / image, strategy_icons / (sid + ".png"))
                except (OSError, ImportError, ValueError) as error:
                    pending.append(f"- {sid} 策略头像特征：{error}")
            else:
                pending.append(f"- {sid}：更新策略头像特征。")
    if strategy_icons.is_dir():
        subprocess.run(["powershell", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File",
                               root / "scripts/generate-strategy-portraits.ps1", "-Source", strategy_icons],
                              cwd=stage, check=True, stdout=subprocess.DEVNULL)
        features.update(read(data / "strategy_portraits.json"))
        save(data / "strategy_portraits.json", features)
    for wanted, summon, pack in ((want, False, sprite_file), (want_summons, True, summon_file)):
        if wanted and render_assets:
            version = (new.source / "commit.txt").read_text().strip()
            render(root, stage, cache.parent / "spine" / version[:7], wanted, summon, actions)
        existing = template_keys(pack) if render_assets and wanted else (summons if summon else sprites)
        for name, (tier, keys, key) in wanted.items():
            absent = sorted(s for s in keys if (key, s, tier) not in existing)
            if absent:
                pending.append(f"- {name} 缺{'召唤物' if summon else '小人'}模板（{tier} 阶）：{'、'.join(absent)}。")
    return ["## 人工补充与素材", "", "- 自选干员按可获取六星角色补齐，换池时复核自选名额、装备类别、转职关系、截图标定的地图格和效果。",
            "- 路标档案馆提供的回合出怪与加成时序需按原始资料核对。",
            "- 缺少战斗模板时，在同一更新命令后加 -Assets；使用 scripts/sprite-render 的锁定依赖。",
            *actions, *(pending or ["- 素材齐全。"]), ""]
