"""固定版本下载、离线生成、验证与发布入口。"""
import argparse
import filecmp
import re
import msvcrt
import shutil
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET
from contextlib import contextmanager
from pathlib import Path

from assets import review as review_assets
from manual import review as review_manual
from operator_roles import generate as generate_roles
from generate import Tables, generate_core, save
from report import catalog_report, operator_report
from source import client_date, fetch, read

ROOT = Path(__file__).resolve().parents[2]
SCRIPTS = ROOT / "scripts"
PLAZA = Path("src/plaza/data/catalog.json")
MOCK = Path("src/ui/src/lib/mock/catalog.json")
HISTORY = Path("src/ui/src/lib/share-history.json")
SHARE_VERSIONS = HISTORY.with_name("share-versions.json")
VERSION = Path("scripts/gamedata/upstream.json")
FILTER = "FullyQualifiedName~SklandParserTests|FullyQualifiedName~EveryCatalogEntryHasUniqueGameIdentifier|FullyQualifiedName~GeneratedRelationshipsAndBossHealthReachCatalog"


def run(*args, cwd=ROOT):
    proc = subprocess.run(args, cwd=cwd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                          encoding="utf-8", errors="replace")
    if proc.returncode:
        raise RuntimeError(f"{Path(args[0]).name} 返回 {proc.returncode}\n{proc.stdout[-5000:]}")
    return proc.stdout.strip()


def copy(source, dest):
    dest.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source, dest)


def dotnet(project):
    run("dotnet", "build", project, "-p:NuGetAudit=false", "--nologo", "-v:q")
    return next(project.glob(f"bin/Debug/*/{project.name}.dll"))


def generate(stage, old, new):
    data = stage / "data"
    activity = new.source / "excel/activity_table.json"
    boards = new.source / "boards"
    conflicts = generate_core(data, old, new)
    dll = dotnet(SCRIPTS / "GenerateCodexExtra")
    run("dotnet", dll, activity, f"{new.act}/{new.version}", "--data-only", cwd=stage)
    def python(name, *args):
        run(sys.executable, "-B", "-X", "utf8", data / (name + ".py"), *args, cwd=stage)
    def node(name, *args):
        run("node", SCRIPTS / name, *args, cwd=stage)
    python("build_operator_profiles", "--gamedata", new.source / "excel")
    python("build_combat_effects")
    python("build_garrison_terrain", boards)
    node("generate-garrison-routes.mjs", boards, activity)
    python("build_garrison_spawns", "--activity", activity, "--enemy-db", new.source / "levels/enemydata/enemy_database.json")
    node("GenerateCodexExtra/generate-enemies.mjs", new.source, boards, activity)
    node("generate-enemy-buffs.mjs", activity, data / "garrison_spawns.json")
    for name in ("prototypes", "summons"):
        node(f"generate-{name}.cjs", new.source / "excel")
        target = data / (name + ".json")
        before, after = read(ROOT / "data" / target.name), read(target)
        # 哈希指向最后一次生成有效内容的表，其他活动更新不单独刷新来源指纹。
        if all(before.get(k) == v for k, v in after.items() if k != "hashes"):
            after["hashes"] = before["hashes"]
            save(target, after)
    return conflicts


def export(stage, details, client, season, date, characters):
    ui = ROOT / "src/ui"
    if not (ui / "node_modules/typescript/package.json").exists():
        run("npm.cmd", "ci", "--prefix", ui, "--no-audit", "--no-fund")
    if not (ui / "dist/index.html").exists():
        run("npm.cmd", "--prefix", ui, "run", "build")
    host_file = stage / "host.json"
    plaza = stage / PLAZA
    host = dotnet(ROOT / "src/StrongholdAssistant.PlazaCatalogExport")
    details.append(run("dotnet", host, stage / "data", plaza, host_file).splitlines()[-1])
    catalog = read(host_file)
    six_stars = {cid for cid, c in characters.items()
                 if cid.startswith("char_") and c["rarity"] == "TIER_6" and not c["isNotObtainable"]}
    missing = six_stars - {op["charId"] for op in catalog["operators"]}
    if missing:
        raise ValueError("宿主目录缺少可获取六星干员：" + "、".join(sorted(missing)))
    details.append(f"宿主目录已覆盖全部 {len(six_stars)} 名可获取六星干员。")
    mock = read(ROOT / MOCK)
    mock.update(catalog)
    mock["enemyBuffs"] = read(stage / "data/enemy_buffs.json")
    save(stage / MOCK, mock, indent=1)
    copy(ROOT / HISTORY, stage / HISTORY)
    copy(ROOT / SHARE_VERSIONS, stage / SHARE_VERSIONS)
    details.append(run("node", SCRIPTS / "gamedata/share.cjs", ROOT / PLAZA, plaza,
                       host_file, stage / MOCK, stage / HISTORY, stage / SHARE_VERSIONS,
                       ROOT / "data", stage / "data", client, season, date))


def tests(stage, target):
    # 既有测试通过程序集旁的 data/ 加载目录，给本轮生成结果独立的测试输出目录。
    project = ROOT / "src/StrongholdAssistant.Tests"
    run("dotnet", "build", project, "-o", target, "-p:NuGetAudit=false", "-v:q")
    shutil.copytree(stage / "data", target / "data", dirs_exist_ok=True)
    result = run("dotnet", "vstest", target / "StrongholdAssistant.Tests.dll", "--TestCaseFilter:" + FILTER,
                 "--ResultsDirectory:" + str(target), "--Logger:trx;LogFileName=catalog.trx")
    counters = ET.parse(target / "catalog.trx").find(".//{*}Counters").attrib
    if int(counters["passed"]) == 0 or counters["passed"] != counters["total"]:
        raise ValueError("目录测试未全部通过：" + result[-1000:])
    return f"森空岛解析、编号唯一性与目录关系测试：{counters['passed']}/{counters['total']} 通过。"


def changed_files(stage, output):
    files = [*stage.glob("data/*.json"), stage / PLAZA, stage / PLAZA.parent / "income-modes.json",
             stage / MOCK, stage / HISTORY, stage / SHARE_VERSIONS, stage / VERSION]
    if output != ROOT:
        files += [p for p in (stage / "data").rglob("*") if p.is_file()]
    files.extend(p for p in (stage / "src/ui/public").rglob("*") if p.is_file())
    files.extend(p for p in (stage / "data").rglob("*") if p.suffix in (".webp", ".png", ".gz"))
    for source in dict.fromkeys(files):
        dest = output / source.relative_to(stage)
        if not source.exists() or (dest.is_file() and filecmp.cmp(source, dest, shallow=False)):
            continue
        if dest.is_file() and source.suffix == ".json" and read(source) == read(dest):
            continue
        yield source, dest


def publish(files):
    # 同卷相邻临时文件再替换；遇到文件占用时，恢复本次已写文件。
    with tempfile.TemporaryDirectory() as backup:
        done = []
        try:
            for i, (source, dest) in enumerate(files):
                prev = Path(backup) / str(i) if dest.exists() else None
                if prev:
                    copy(dest, prev)
                dest.parent.mkdir(parents=True, exist_ok=True)
                with tempfile.NamedTemporaryFile(dir=dest.parent, delete=False) as f:
                    name = Path(f.name)
                try:
                    shutil.copyfile(source, name)
                    name.replace(dest)
                finally:
                    name.unlink(missing_ok=True)
                done.append((dest, prev))
        except BaseException:
            for dest, prev in reversed(done):
                if prev:
                    copy(prev, dest)
                else:
                    dest.unlink()
            raise


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--commit", default="master")
    parser.add_argument("--dry-run", action="store_true")
    parser.add_argument("--assets", action="store_true")
    parser.add_argument("--source", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    output = args.output.resolve() if args.output else ROOT
    if args.source and (output == ROOT or output.is_relative_to(ROOT / "data") or not args.output):
        parser.error("临时表演练需要独立的 -OutputDirectory")
    lock_dir = output / "out/gamedata"
    lock_dir.mkdir(parents=True, exist_ok=True)
    with (lock_dir / "update.lock").open("a+b") as lock:
        lock.seek(0)
        try:
            msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
        except OSError as error:
            raise RuntimeError("同一输出目录已有更新正在运行") from error
        update(args, output)


def update(args, output):
    common = Path(run("git", "rev-parse", "--path-format=absolute", "--git-common-dir"))
    cache = common.parent / "docs/research/refs/gamedata"
    lines, timings, details = [], [], []
    @contextmanager
    def step(name):
        start = time.monotonic()
        print(name, flush=True)
        try:
            yield
        finally:
            timings.append(f"- {name}　{time.monotonic() - start:.1f} 秒")
    with step("下载并核实输入版本"):
        source = args.source.resolve() if args.source else fetch(cache, args.commit, with_client=not args.dry_run)
        sha = (source / "commit.txt").read_text().strip()
        if not re.fullmatch("[0-9a-f]{40}", sha):
            raise ValueError("commit.txt 应为完整的上游 SHA")
        versions = read(ROOT / VERSION)
        prior = versions["commit"]
        # 同一版本补素材时仍对比上次更新前的原表；本地演练按当前已交付版本对比。
        if not args.source and sha == prior:
            prior = versions.get("previousCommit", prior)
        baseline = fetch(cache, prior)
        old = Tables(baseline)
        new = old if source == baseline else Tables(source)
    run_dir = output / "out/gamedata" / sha[:7]
    run_dir.mkdir(parents=True, exist_ok=True)
    report = run_dir / "report.md"
    season = f"{new.act}/{new.version}"
    lines += ["# 游戏数据更新报告", "", f"基准提交 {baseline.name}，目标提交 {sha}。"
              + ("**临时表演练**" if args.source else ""), "",
              (source / "data_version.txt").read_text(encoding="utf-8-sig").strip(), "",
              f"{'**赛季变化** ' if (old.act, old.version) != (new.act, new.version) else '赛季 '}"
              f"{old.act}/{old.version} → {season}", ""]
    try:
        with tempfile.TemporaryDirectory(dir=run_dir) as temporary:
            stage = Path(temporary)
            with step("生成目录、资料与关卡"):
                shutil.copytree(ROOT / "data", stage / "data", ignore=shutil.ignore_patterns("__pycache__"))
                try:
                    conflicts = generate(stage, old, new)
                except Exception:
                    # 派生生成器遇到未知结构时仍提供能够定位问题的卡池与原表变化。
                    lines += operator_report(ROOT, stage / "data", old, new)
                    raise
            with step("逐项比较与人工复核清单"):
                lines += operator_report(ROOT, stage / "data", old, new)
                lines += catalog_report(ROOT / "data", stage / "data", old, new)
                lines += review_manual(stage / "data", old, new)
                role_changes = generate_roles(stage / "data", ROOT / "data")
                lines += ["## 定位规则变动待复核", "", *(role_changes or ["无变动。"]), ""]
                if conflicts:
                    lines += ["### 上游与人工值冲突", "", *conflicts, ""]
            with step("核对与补充素材"):
                lines += review_assets(ROOT, stage, old, new, cache, args.assets and not args.dry_run, not args.dry_run)
            if args.dry_run:
                details.append("预演，仅生成报告。")
            else:
                with step("导出广场、同步预览、验证历史分享码"):
                    client_file = source / "client.txt"
                    client = "" if args.source and not client_file.is_file() else client_file.read_text().strip()
                    latest = read(ROOT / SHARE_VERSIONS)["versions"][-1]
                    date = client_date(source, sha, client) if client and client != latest["client"] else latest["date"]
                    export(stage, details, client, season, date, new.table("character_table"))
                with step("目录关系与森空岛解析测试"):
                    details.append(tests(stage, stage / "test-bin"))
                if not args.source:
                    path = stage / VERSION
                    path.parent.mkdir(parents=True, exist_ok=True)
                    save(path, {"commit": sha, "previousCommit": prior})
                with step("写入通过验证的文件"):
                    files = list(changed_files(stage, output))
                    publish(files)
                    details.append(f"写入 {len(files)} 个文件。")
                    if output == ROOT:
                        details.extend("- " + dest.relative_to(output).as_posix() for _, dest in files)
    except Exception as error:
        details.append("失败：\n\n" + str(error))
        raise
    finally:
        report.write_text("\n".join([*lines, "## 验证", "", *details, "", "## 耗时", "", *timings, ""]), encoding="utf-8")
        print(report, flush=True)


if __name__ == "__main__":
    main()
