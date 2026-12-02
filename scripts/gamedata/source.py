"""下载固定提交中的国服游戏表和赛季关卡。"""
import json
import re
import tempfile
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from pathlib import Path
from urllib.parse import quote
from urllib.request import urlopen

API = "https://api.github.com/repos/Kengxxiao/ArknightsGameData"
RAW = "https://raw.githubusercontent.com/Kengxxiao/ArknightsGameData"
TABLES = ("activity_table", "character_table", "skill_table", "range_table", "uniequip_table",
          "handbook_team_table", "battle_equip_table", "skin_table", "enemy_handbook_table", "char_patch_table")
CLIENT = re.compile(r"\bClient:\s*(\d+\.\d+\.\d+)\b")


def read(path):
    return json.loads(Path(path).read_bytes())


def current(activity):
    seasons = activity["activity"]["AUTOCHESS"]
    act = max((s for s in seasons if re.fullmatch(r"act\d+autochess", s)),
              key=lambda s: int(s[3:-9]))
    version = max((v for v in seasons[act] if re.fullmatch(r"V\d+(?:_\d+)*", v)),
                  key=lambda v: tuple(map(int, v[1:].split("_"))))
    return act, version


def client_date(source, sha, client):
    record = source / "date.txt"
    if record.is_file():
        return record.read_text().strip()
    # 更新器可能跳过同客户端的几次热更新，沿国服版本表找到这个客户端第一次出现的提交。
    page = 1
    first = None
    while True:
        url = f"{API}/commits?sha={sha}&path=zh_CN/gamedata/excel/data_version.txt&per_page=30&page={page}"
        with urlopen(url, timeout=60) as response:
            commits = json.load(response)
        for item in commits:
            commit = item["commit"]
            version = CLIENT.search(commit["message"].partition("\n")[0])
            if not version:
                continue
            if version[1] != client:
                break
            first = commit["committer"]["date"]
        else:
            if len(commits) == 30:
                page += 1
                continue
        break
    if first is None:
        raise ValueError(f"未在上游版本表提交中找到客户端 {client}")
    date = datetime.fromisoformat(first.replace("Z", "+00:00")).astimezone(timezone(timedelta(hours=8))).date().isoformat()
    record.write_text(date + "\n", encoding="ascii")
    return date


def fetch(cache, commit, *, with_client=False):
    # 固定提交可以离线复跑；分支名每次重新解析。
    sha = None
    if re.fullmatch("[0-9a-f]{7,40}", commit):
        saved = cache / commit[:7] / "commit.txt"
        if saved.is_file():
            cached = saved.read_text().strip()
            if cached.startswith(commit):
                sha = cached
    client = None
    if not sha or (with_client and not (cache / sha[:7] / "client.txt").is_file()):
        with urlopen(f"{API}/commits/{quote(commit, safe='')}", timeout=60) as response:
            metadata = json.load(response)
        sha = metadata["sha"]
        title = metadata["commit"]["message"].partition("\n")[0]
        match = CLIENT.search(title)
        if match:
            client = match[1]
        elif with_client:
            raise ValueError(f"上游提交标题缺少客户端版本：{title}")
    if not re.fullmatch("[0-9a-f]{40}", sha):
        raise ValueError("上游提交号无效")
    target = cache / sha[:7]
    target.mkdir(parents=True, exist_ok=True)
    record = target / "commit.txt"
    if record.exists() and record.read_text().strip() != sha:
        raise ValueError(f"缓存短提交号冲突：{target.name}")
    if not record.exists():
        record.write_text(sha + "\n", encoding="ascii")
    if client:
        (target / "client.txt").write_text(client + "\n", encoding="ascii")

    def download(pair):
        remote, local = pair
        path = target / local
        if path.is_file():
            return
        path.parent.mkdir(parents=True, exist_ok=True)
        # 完整读取后才发布缓存，失败时下次仍会下载。
        url = f"{RAW}/{sha}/zh_CN/{remote}"
        with urlopen(url, timeout=120) as response:
            content = response.read()
        if local.endswith(".json"):
            json.loads(content)
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as tmp:
            tmp.write(content)
        Path(tmp.name).replace(path)

    files = [(f"gamedata/excel/{n}.json", f"excel/{n}.json") for n in TABLES]
    enemy = "levels/enemydata/enemy_database.json"
    files.extend([("gamedata/" + enemy, enemy), ("gamedata/excel/data_version.txt", "data_version.txt")])
    with ThreadPoolExecutor(max_workers=6) as pool:
        list(pool.map(download, files))
        activity = read(target / "excel/activity_table.json")
        act, version = current(activity)
        season = activity["activity"]["AUTOCHESS"][act][version]
        # 战斗可引用往季关卡，保留实际目录与完整文件名。
        levels = {e["levelId"].lower() for mode in season["battleDataDict"].values()
                  for entries in mode.values() for e in entries}
        levels.update(f"activities/{s.split('_')[0]}/level_{s}" for s in season["stageDatasDict"])
        for level in levels:
            if not re.fullmatch(r"activities/act\d+autochess/level_[a-z0-9_]+", level):
                raise ValueError(f"未知关卡路径：{level}")
        list(pool.map(download, [("gamedata/levels/" + l + ".json", "boards/" + l.split("/")[-1] + ".json")
                                 for l in sorted(levels)]))
    return target
