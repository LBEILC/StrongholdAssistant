// 移植自 AlphaArk v0.3.1 engine/src/gen.rs（GPL-3.0-or-later）。
// 2026-12-23 修改，详见 README.md。
//! 固定 SHGENRS4 站位模型，按干员、格子、朝向的联合概率逐步贪心解码。
mod decoder;
mod features;
mod kernel;
mod weights;
use crate::truthy;
use kernel::Packed;
use serde_json::{json, Value};
use std::collections::{HashMap, HashSet};

const T: usize = 24;
const NR: i32 = 19;
const NC: i32 = 21;
const G: usize = (NR * NC) as usize;
const GEO: usize = 7;
const K_PAD: u8 = 0;
const K_BENCH: u8 = 1;
const K_FIELD: u8 = 2;
const K_TOKEN: u8 = 3;
const C_MELEE: u8 = 0;
const C_ANY: u8 = 1;
const C_HIGH: u8 = 2;
const T_MELEE: u8 = 1;
const T_RANGED: u8 = 2;
const DIRS: [&str; 4] = ["UP", "RIGHT", "DOWN", "LEFT"];

const DVEC: [(i32, i32); 4] = [(1, 0), (0, 1), (-1, 0), (0, -1)];
const NEG: f32 = -1e9;

fn di(d: &str) -> Option<usize> {
    DIRS.iter().position(|x| *x == d)
}
struct Lin {
    w: Packed,
    b: Vec<f32>,
}
impl Lin {
    fn i(&self) -> usize {
        self.w.k
    }
}
struct Ln {
    g: Vec<f32>,
    b: Vec<f32>,
}
struct Layer {
    ln1: Ln,
    qkv: Lin,
    out: Lin,
    ln2: Ln,
    ff1: Lin,
    ff2: Lin,
}
struct Net {
    d: usize,
    heads: usize,
    dh: usize,
    fs: usize,
    nb: usize,
    idemb: Vec<f32>,
    kemb: Vec<f32>,
    remb: Vec<f32>,
    cemb: Vec<f32>,
    demb: Vec<f32>,
    clsemb: Vec<f32>,
    pclsemb: Vec<f32>,
    semb: Vec<f32>,
    bemb: Vec<f32>,
    typ: Vec<f32>,
    piece_in: (Lin, Lin),
    tile_in: (Lin, Lin),
    glob_in: (Lin, Lin),
    layers: Vec<Layer>,
    norm: Ln,
    piece_head: (Lin, Lin),
    pu: Lin,
    tv: Lin,
    gg: Lin,
    dd: Vec<f32>,
    fr: Lin,
    bh: Lin,
    gc: Lin,
    ph_ln: Ln,
    ph2: Lin,
    ph4: Lin,

    teremb: Vec<f32>,

    lpg: Packed,
    lpp: Packed,

    sumemb: Vec<f32>,
    gate: Lin,
}

const SUMMON_ROWS: usize = 64;
const KO: usize = 16;

struct ChessRec {
    sid: usize,
    tier: Option<f64>,
    position: Option<String>,
    hitfly: bool,
    bonds: Vec<String>,
    gk: Vec<usize>,
    rg: Vec<(i32, i32)>,
    pcls: u8,
}
struct TabChess {
    place: String,
    tokens: Vec<String>,
    owner: Vec<(i32, i32)>,
}
type Grid = Vec<(i32, i32)>;
type TokenRange = (Grid, HashMap<String, Grid>);
struct Tab {
    bi: HashMap<String, usize>,
    nbond: usize,
    ngk: usize,
    basei: HashMap<String, usize>,
    eki: HashMap<String, usize>,
    ne: usize,
    sti: HashMap<String, usize>,
    bosses: Vec<String>,
    chess: HashMap<String, ChessRec>,
    stages: HashMap<String, HashMap<String, Vec<(i32, i32)>>>,
    tab_chess: HashMap<String, TabChess>,
    tab_tokens: HashMap<String, String>,
    tok_inside: HashSet<String>,
    tok_outside: HashSet<String>,
    adj_token: String,
    log1p: Vec<f32>,

    terrain: Vec<Vec<u8>>,

    lp: crate::lpfeat::LpTab,

    sumrow: HashMap<String, usize>,
    tok_range: HashMap<String, TokenRange>,
}

pub struct Model {
    net: Net,
    tab: Tab,
}
fn pairs(v: &Value) -> Vec<(i32, i32)> {
    v.as_array()
        .map(|a| {
            a.iter()
                .filter_map(|x| {
                    let x = x.as_array()?;
                    Some((x.first()?.as_f64()? as i32, x.get(1)?.as_f64()? as i32))
                })
                .collect()
        })
        .unwrap_or_default()
}
fn strs(v: &Value) -> Vec<String> {
    v.as_array()
        .map(|a| {
            a.iter()
                .filter_map(|x| x.as_str().map(|s| s.to_string()))
                .collect()
        })
        .unwrap_or_default()
}

struct Feats {
    sn: usize,
    sid: Vec<usize>,
    sf: Vec<f32>,
    kind: Vec<u8>,
    pcls: Vec<u8>,
    rg: Vec<Vec<(i32, i32)>>,
    tok: Vec<i32>,
    tokd: Vec<i32>,
    ys: Vec<i32>,
    ds: Vec<i32>,
    gl: Vec<f32>,
    ecnt: Vec<f32>,
    stage: usize,
    bossid: usize,
    tiles: Vec<i32>,
    tcls: Vec<u8>,
    route: Vec<[f32; 3]>,
    // 当前要放置的槽位，先干员后召唤物。
    fsl: Vec<usize>,
    xm: Option<Vec<bool>>,
    prio: Vec<bool>,
    pinned: Vec<bool>,

    lpv: Vec<f32>,
    lpk: Vec<u8>,

    sm_on: bool,
    late: Vec<bool>,
    sm_own: Vec<i32>,
    sm_rule: Vec<u8>,
    sm_grid: Vec<Vec<(i32, i32)>>,
    smid: Vec<usize>,
    rows: Vec<Row>,
}

#[derive(Clone)]
enum Row {
    None,
    Fix(Value, String, String),
    Op(Value),
    Sm(Value),
}

struct SmCopy {
    uid: Value,
    id: String,
    own: Value,
    at: Option<String>,
    j: usize,
}

fn tile_index(k: &str) -> Option<i32> {
    let (r, c) = rc_of(k)?;
    if !(0..NR).contains(&r) || !(0..NC).contains(&c) {
        return None;
    }
    Some(r * NC + c)
}
fn rc_of(k: &str) -> Option<(i32, i32)> {
    let (a, b) = k.split_once(',')?;
    Some((a.trim().parse().ok()?, b.trim().parse().ok()?))
}
fn tile_key(i: i32) -> String {
    format!("{},{}", i.div_euclid(NC), i.rem_euclid(NC))
}

fn rot(dr: i32, dc: i32, d: &str) -> (i32, i32) {
    match d {
        "UP" => (dc, -dr),
        "LEFT" => (-dr, -dc),
        "DOWN" => (-dc, dr),
        _ => (dr, dc),
    }
}

fn py_num(v: &Value) -> String {
    match v {
        Value::Number(n) if n.is_i64() || n.is_u64() => n.to_string(),
        Value::Number(n) => {
            let x = n.as_f64().unwrap();
            if x.fract() == 0.0 && x.abs() < 1e16 {
                format!("{:.1}", x)
            } else {
                format!("{}", x)
            }
        }
        other => other.to_string(),
    }
}
fn pstr<'a>(p: &'a Value, k: &str) -> Option<&'a str> {
    p.get(k).and_then(|x| x.as_str())
}
fn pdir(p: &Value) -> &str {
    match p.get("d") {
        Some(Value::String(s)) if !s.is_empty() => s.as_str(),
        _ => "RIGHT",
    }
}
fn is_kind(p: &Value) -> bool {
    truthy(p.get("kind"))
}
fn at_of(p: &Value) -> Option<&str> {
    if truthy(p.get("at")) {
        p.get("at").and_then(|x| x.as_str())
    } else {
        None
    }
}

fn vstr(v: &Value) -> String {
    match v {
        Value::Number(n) => n.to_string(),
        Value::String(s) => s.clone(),
        other => other.to_string(),
    }
}
fn uid_str(p: &Value) -> String {
    p.get("uid").map(vstr).unwrap_or_else(|| "None".into())
}
fn sig(plan: &[Value]) -> String {
    let mut v: Vec<String> = plan
        .iter()
        .map(|e| {
            format!(
                "{}@{}:{}",
                vstr(&e[0]),
                e[1].as_str().unwrap_or(""),
                e[2].as_str().unwrap_or("")
            )
        })
        .collect();
    v.sort();
    v.join(" ")
}
fn start_of(s: &Value) -> Vec<Value> {
    s["pieces"]
        .as_array()
        .map(|a| {
            a.iter()
                .filter(|p| at_of(p).is_some())
                .map(|p| json!([p["uid"], at_of(p).unwrap(), pdir(p)]))
                .collect()
        })
        .unwrap_or_default()
}

impl Model {
    fn plan_of(&self, s: &Value, f: &Feats, cur_t: &[i32], cur_d: &[i32]) -> Option<Vec<Value>> {
        let mut plan = vec![];
        if f.sm_on {
            let mut late = vec![];
            for (i, r) in f.rows.iter().enumerate() {
                let (u, op) = match r {
                    Row::None => continue,
                    Row::Fix(u, at, d) => {
                        plan.push(json!([u, at, d]));
                        continue;
                    }
                    Row::Op(u) => (u, true),
                    Row::Sm(u) => (u, false),
                };
                if cur_t[i] < 0 {
                    if op {
                        return None;
                    }
                    continue;
                }
                let row = json!([
                    u,
                    tile_key(f.tiles[cur_t[i] as usize]),
                    DIRS[cur_d[i] as usize]
                ]);
                if op {
                    plan.push(row);
                } else {
                    late.push(row);
                }
            }
            plan.extend(late);
            return Some(plan);
        }
        for (i, p) in s["pieces"].as_array()?.iter().enumerate() {
            let at = match at_of(p) {
                Some(a) => a,
                None => continue,
            };
            if i >= T || f.kind[i] != K_FIELD {
                plan.push(json!([p["uid"], at, pdir(p)]));
                continue;
            }
            if cur_t[i] < 0 {
                return None;
            }
            plan.push(json!([
                p["uid"],
                tile_key(f.tiles[cur_t[i] as usize]),
                DIRS[cur_d[i] as usize]
            ]));
        }
        Some(plan)
    }

    fn plan_legal_sm(&self, s: &Value, plan: &[Value]) -> Option<String> {
        let pieces = s["pieces"].as_array()?;
        let board: Vec<(String, &Value)> = pieces
            .iter()
            .filter(|p| at_of(p).is_some())
            .map(|p| (uid_str(p), p))
            .collect();
        let bget = |u: &str| board.iter().rev().find(|x| x.0 == u).map(|x| x.1);
        let dm: HashMap<String, String> = s["deployMap"]
            .as_array()?
            .iter()
            .filter_map(|e| Some((e[0].as_str()?.to_string(), e[1].as_str()?.to_string())))
            .collect();
        let ops: Vec<&String> = board
            .iter()
            .filter(|x| !is_kind(x.1))
            .map(|x| &x.0)
            .collect();
        let sm: Vec<(String, &Value)> = s["summons"]
            .as_array()?
            .iter()
            .map(|m| (m.get("uid").map(vstr).unwrap_or_default(), m))
            .collect();
        let sget = |u: &str| sm.iter().rev().find(|x| x.0 == u).map(|x| x.1);
        let own_of = |u: &str| {
            sget(u)
                .and_then(|m| m.get("own"))
                .map(vstr)
                .unwrap_or_else(|| "None".into())
        };
        let (mut used, mut occ): (Vec<(String, usize)>, Vec<String>) = (vec![], vec![]);
        let mut wh: Vec<(String, String, String)> = vec![];
        for e in plan {
            let u = vstr(&e[0]);
            let (k, d) = (
                e[1].as_str().unwrap_or("").to_string(),
                e[2].as_str().unwrap_or("").to_string(),
            );
            let on = bget(&u).is_some();
            if !on && sget(&u).map(|m| at_of(m).is_some()).unwrap_or(true) {
                return Some(format!("{} not on the board", u));
            }
            let n = used.iter().find(|x| x.0 == u).map(|x| x.1).unwrap_or(0);
            if on && n > 0 {
                return Some(format!("{} twice", u));
            }
            if !on {
                let m = sget(&u).unwrap();
                if !ops.contains(&&own_of(&u)) {
                    return Some(format!("summon {} has no summoner on the board", u));
                }
                if m.get("sim") == Some(&Value::Bool(false)) {
                    return Some(format!("summon {} cannot be fielded (no battle kit)", u));
                }
                let cnt = m
                    .get("n")
                    .and_then(|x| x.as_f64())
                    .filter(|x| *x != 0.0)
                    .unwrap_or(1.0) as usize;
                if n >= cnt {
                    return Some(format!("summon stack {} has {} copies", u, cnt));
                }
            }
            if occ.contains(&k) {
                return Some(format!("{} taken twice", k));
            }
            if di(&d).is_none() {
                return Some(format!("bad dir {}", d));
            }
            match used.iter_mut().find(|x| x.0 == u) {
                Some(x) => x.1 += 1,
                None => used.push((u.clone(), 1)),
            }
            occ.push(k.clone());
            if on {
                wh.retain(|x| x.0 != u);
                wh.push((u, k, d));
            }
        }
        for (u, p) in &board {
            if used.iter().any(|x| &x.0 == u) {
                continue;
            }
            if pstr(p, "kind") == Some("token") && ops.contains(&&own_of(u)) {
                continue;
            }
            return Some("missing pieces".into());
        }
        for e in plan {
            let u = vstr(&e[0]);
            let k = e[1].as_str().unwrap_or("");
            let tok = json!({ "id": sget(&u).and_then(|m| pstr(m, "id")).unwrap_or(""), "kind": "token" });
            let p = bget(&u).unwrap_or(&tok);
            if is_kind(p) && pstr(p, "kind") != Some("token") {
                continue;
            }
            let pl = self.tab.piece_place(p);
            let t = match dm.get(k) {
                None => return Some(format!("{} off the deploy map at {}", u, k)),
                Some(t) => t,
            };
            if pl == "melee" && t != "melee" {
                return Some(format!("{} melee on {}", u, k));
            }
            if pl == "high" && t == "melee" {
                return Some(format!("{} high on {}", u, k));
            }
            if pstr(p, "kind") != Some("token") {
                continue;
            }
            let tid = pstr(p, "id").unwrap_or("");
            let own = own_of(&u);
            let (inside, outside) = (
                self.tab.tok_inside.contains(tid),
                self.tab.tok_outside.contains(tid),
            );
            let w = match wh.iter().find(|x| x.0 == own) {
                Some(w) if inside || outside => w,
                _ => continue,
            };
            let ((r, c), (tr, tc)) = (rc_of(&w.1)?, rc_of(k)?);
            let oid = bget(&own).and_then(|o| pstr(o, "id")).unwrap_or("");
            if self
                .tab
                .owner_cells(oid, tid, r, c, &w.2)
                .contains(&(tr, tc))
                != inside
            {
                return Some(format!("summon {} out of its owner's range rule", u));
            }
        }
        None
    }
    fn plan_legal(&self, s: &Value, plan: &[Value]) -> Option<String> {
        if s.get("summons").map(|x| !x.is_null()).unwrap_or(false) {
            return self.plan_legal_sm(s, plan);
        }
        let pieces = s["pieces"].as_array()?;
        let by: Vec<(String, usize)> = pieces
            .iter()
            .enumerate()
            .filter(|(_, p)| at_of(p).is_some())
            .map(|(i, p)| (uid_str(p), i))
            .collect();
        let byi = |u: &str| by.iter().rev().find(|x| x.0 == u).map(|x| x.1);
        let dm: HashMap<String, String> = s["deployMap"]
            .as_array()?
            .iter()
            .filter_map(|e| Some((e[0].as_str()?.to_string(), e[1].as_str()?.to_string())))
            .collect();
        let (mut seen, mut occ): (Vec<String>, Vec<String>) = (vec![], vec![]);
        let mut wh: Vec<(String, String, String)> = vec![];
        for e in plan {
            let u = vstr(&e[0]);
            let (k, d) = (
                e[1].as_str().unwrap_or("").to_string(),
                e[2].as_str().unwrap_or("").to_string(),
            );
            if byi(&u).is_none() {
                return Some(format!("{} not on the board", u));
            }
            if seen.contains(&u) {
                return Some(format!("{} twice", u));
            }
            if occ.contains(&k) {
                return Some(format!("{} taken twice", k));
            }
            if di(&d).is_none() {
                return Some(format!("bad dir {}", d));
            }
            seen.push(u.clone());
            occ.push(k.clone());
            wh.retain(|x| x.0 != u);
            wh.push((u, k, d));
        }
        let mut su: Vec<&String> = seen.iter().collect();
        su.sort();
        su.dedup();
        let mut bu: Vec<&String> = by.iter().map(|x| &x.0).collect();
        bu.sort();
        bu.dedup();
        if su != bu {
            return Some("missing pieces".into());
        }
        for (u, k, _) in &wh {
            let p = &pieces[byi(u).unwrap()];
            if is_kind(p) && pstr(p, "kind") != Some("token") {
                continue;
            }
            let pl = self.tab.piece_place(p);
            let t = match dm.get(k) {
                None => return Some(format!("{} off the deploy map at {}", u, k)),
                Some(t) => t,
            };
            if pl == "melee" && t != "melee" {
                return Some(format!("{} melee on {}", u, k));
            }
            if pl == "high" && t == "melee" {
                return Some(format!("{} high on {}", u, k));
            }
        }
        let where_ = |p: &Value| -> Option<(i32, i32, String)> {
            let u = uid_str(p);
            let w = wh.iter().find(|x| x.0 == u)?;
            let (r, c) = rc_of(&w.1)?;
            Some((r, c, w.2.clone()))
        };
        for (ti, own, how) in self.tab.token_owners(pieces) {
            if how == 0 {
                continue;
            }
            let t = &pieces[ti];
            let tid = pstr(t, "id").unwrap_or("");
            let (tr, tc, _) = where_(t)?;
            let inside = self.tab.tok_inside.contains(tid);
            let ok_any = own.iter().any(|&o| {
                let op = &pieces[o];
                match where_(op) {
                    Some((r, c, d)) => {
                        self.tab
                            .owner_cells(pstr(op, "id").unwrap_or(""), tid, r, c, &d)
                            .contains(&(tr, tc))
                            == inside
                    }
                    None => false,
                }
            });
            if !ok_any {
                return Some(format!(
                    "summon {} out of its owner's range rule",
                    uid_str(t)
                ));
            }
        }
        None
    }

    pub fn respond(&self, req: &Value) -> Option<Value> {
        let s = &req["state"];
        if !valid(req) {
            return None;
        }
        let start = start_of(s);
        let reply = |plan: &[Value], src: &str, fb: Value, nill: usize| {
            json!({
                "plan": plan, "src": src, "changed": sig(plan) != sig(&start), "mode":"b",
                "vStart":null,"vPick":null,"gain":null,"fallback":fb,"illegal":nill,"plans":null
            })
        };
        let f = match self.tab.feats(s) {
            Ok(f) => f,
            Err(why) => return Some(reply(&start, "start", json!(format!("feats: {}", why)), 0)),
        };
        let (ct, cd) = self.decode(&f)?;
        let why = match self.plan_of(s, &f, &ct, &cd) {
            None => "unplaced".to_owned(),
            Some(plan) => match self.plan_legal(s, &plan) {
                None => return Some(reply(&plan, "greedy", Value::Null, 0)),
                Some(why) => why,
            },
        };
        Some(reply(&start, "start", json!(format!("greedy {}", why)), 1))
    }
}
// 地图外的偏移和飞行路径可以为负，限制跨度，避免旋转溢出和插值时按外部数值无限分配。
fn valid_pair(point: &Value) -> bool {
    (0..2).all(|i| point[i].as_f64().is_some_and(|n| n.abs() <= G as f64))
}

fn valid(req: &Value) -> bool {
    let s = &req["state"];
    if !req["mode"].is_null() && req["mode"] != "b" {
        return false;
    }
    let (Some(pieces), Some(map)) = (s["pieces"].as_array(), s["deployMap"].as_array()) else {
        return false;
    };

    if map.len() > G || pieces.len() > G {
        return false;
    }
    let mut tiles = HashSet::new();
    for e in map {
        let Some(index) = e[0].as_str().and_then(tile_index) else {
            return false;
        };
        if !matches!(e[1].as_str(), Some("melee" | "ranged")) || !tiles.insert(index) {
            return false;
        }
    }
    for p in pieces {
        // _sm 只由内部展开召唤物时生成，不接受外部索引。
        if p.get("_sm").is_some()
            || !(p["uid"].is_string() || p["uid"].is_number())
            || !p["id"].is_string()
            || (!p["at"].is_null() && p["at"].as_str().and_then(tile_index).is_none())
        {
            return false;
        }
        if let Some(grid) = p["rec"]["rangeGrid"].as_array() {
            if grid.len() > G || grid.iter().any(|point| !valid_pair(point)) {
                return false;
            }
        }
    }
    if !s["summons"].is_null() {
        let Some(sm) = s["summons"].as_array() else {
            return false;
        };
        if sm.len() > G
            || sm
                .iter()
                .any(|m| !m["n"].is_null() && m["n"].as_u64().is_none_or(|v| v > T as u64))
        {
            return false;
        }
    }
    if let Some(routes) = s["wave"]["routes"].as_array() {
        if routes.len() > 4096 {
            return false;
        }
        for r in routes {
            for k in ["s", "e"] {
                if !r[k].is_null() && !valid_pair(&r[k]) {
                    return false;
                }
            }
        }
    }
    true
}
