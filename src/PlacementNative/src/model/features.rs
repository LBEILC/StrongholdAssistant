// 移植自 AlphaArk v0.3.1 engine/src/gen.rs（GPL-3.0-or-later）。
// 2026-12-23 修改，详见 README.md。
//! 将棋盘、整备区、波次和召唤物编码成模型输入。
use super::*;
impl Tab {
    fn rec_of<'a>(&self, p: &'a Value) -> Option<&'a Value> {
        p.get("rec")
            .filter(|r| r.as_object().map(|o| !o.is_empty()).unwrap_or(false))
    }

    fn piece_class(&self, p: &Value) -> u8 {
        match self.rec_of(p) {
            None => self
                .chess
                .get(pstr(p, "id").unwrap_or(""))
                .map(|c| c.pcls)
                .unwrap_or(C_ANY),
            Some(r) => {
                let pos = r
                    .get("position")
                    .and_then(|x| x.as_str())
                    .filter(|s| !s.is_empty())
                    .unwrap_or("ALL")
                    .to_uppercase();
                if pos == "MELEE" && r.get("placeOnRanged") != Some(&Value::Bool(true)) {
                    C_MELEE
                } else {
                    C_ANY
                }
            }
        }
    }

    fn range_of(&self, p: &Value) -> Vec<(i32, i32)> {
        if let Some(r) = self.rec_of(p) {
            let g = pairs(r.get("rangeGrid").unwrap_or(&Value::Null));
            if !g.is_empty() {
                return g;
            }
        }
        match self.chess.get(pstr(p, "id").unwrap_or("")) {
            Some(c) => c.rg.clone(),
            None => vec![(0, 0)],
        }
    }

    pub(super) fn piece_place(&self, p: &Value) -> String {
        if pstr(p, "kind") == Some("token") {
            return self
                .tab_tokens
                .get(pstr(p, "id").unwrap_or(""))
                .cloned()
                .unwrap_or_else(|| "all".into());
        }
        if self.rec_of(p).is_some() {
            return if self.piece_class(p) == C_MELEE {
                "melee".into()
            } else {
                "all".into()
            };
        }
        self.tab_chess
            .get(pstr(p, "id").unwrap_or(""))
            .map(|c| c.place.clone())
            .unwrap_or_else(|| "all".into())
    }

    pub(super) fn owner_cells(
        &self,
        owner_id: &str,
        token_id: &str,
        r: i32,
        c: i32,
        d: &str,
    ) -> Vec<(i32, i32)> {
        let adj = [(0, 1), (1, 0), (0, -1), (-1, 0)];
        let grid: Vec<(i32, i32)> = if token_id == self.adj_token {
            adj.to_vec()
        } else {
            self.tab_chess
                .get(owner_id)
                .map(|x| x.owner.clone())
                .unwrap_or_default()
        };
        grid.iter()
            .map(|&(dr, dc)| {
                let (a, b) = rot(dr, dc, d);
                (r + a, c + b)
            })
            .collect()
    }

    pub(super) fn token_owners(&self, pieces: &[Value]) -> Vec<(usize, Vec<usize>, u8)> {
        let mut out = vec![];
        let field: Vec<usize> = (0..pieces.len())
            .filter(|&i| !is_kind(&pieces[i]) && at_of(&pieces[i]).is_some())
            .collect();
        for (ti, t) in pieces.iter().enumerate() {
            if pstr(t, "kind") != Some("token") || at_of(t).is_none() {
                continue;
            }
            let tid = pstr(t, "id").unwrap_or("");
            if !self.tok_inside.contains(tid) && !self.tok_outside.contains(tid) {
                continue;
            }
            let cands: Vec<usize> = field
                .iter()
                .copied()
                .filter(|&i| {
                    self.tab_chess
                        .get(pstr(&pieces[i], "id").unwrap_or(""))
                        .map(|c| c.tokens.iter().any(|x| x == tid))
                        .unwrap_or(false)
                })
                .collect();
            if cands.is_empty() {
                out.push((ti, vec![], 0));
                continue;
            }
            if cands.len() == 1 {
                out.push((ti, cands, 1));
                continue;
            }
            let (tr, tc) = rc_of(at_of(t).unwrap()).unwrap_or((-99, -99));
            let inside = self.tok_inside.contains(tid);
            let fit: Vec<usize> = cands
                .iter()
                .copied()
                .filter(|&i| {
                    let p = &pieces[i];
                    let (pr, pc) = rc_of(at_of(p).unwrap()).unwrap_or((-99, -99));
                    self.owner_cells(pstr(p, "id").unwrap_or(""), tid, pr, pc, pdir(p))
                        .contains(&(tr, tc))
                        == inside
                })
                .collect();
            if fit.len() == 1 {
                out.push((ti, fit, 2));
            } else {
                out.push((ti, cands, 3));
            }
        }
        out
    }

    fn route_tiles(&self, stage: &str, r: &Value) -> Result<Vec<(i32, i32)>, String> {
        let (s, e) = (r.get("s"), r.get("e"));
        if !truthy(s) || !truthy(e) {
            return Ok(vec![]);
        }
        let (s, e) = (s.unwrap(), e.unwrap());
        let gp = self
            .stages
            .get(stage)
            .ok_or_else(|| format!("error KeyError('{}')", stage))?;
        let key = format!(
            "{},{}->{},{}",
            py_num(&s[0]),
            py_num(&s[1]),
            py_num(&e[0]),
            py_num(&e[1])
        );
        if pstr(r, "m") != Some("FLY") {
            if let Some(p) = gp.get(&key) {
                return Ok(p.clone());
            }
        }
        let f = |v: &Value| v.as_f64().unwrap_or(0.0);
        let (s0, s1, e0, e1) = (f(&s[0]), f(&s[1]), f(&e[0]), f(&e[1]));
        let n = (e0 - s0).abs().max((e1 - s1).abs());
        let n = if n == 0.0 { 1.0 } else { n };
        Ok((0..=(n as i64))
            .map(|k| {
                let k = k as f64;
                (
                    (s0 + (e0 - s0) * k / n).round_ties_even() as i32,
                    (s1 + (e1 - s1) * k / n).round_ties_even() as i32,
                )
            })
            .collect())
    }

    fn token_range(&self, tid: &str, owner_id: &str) -> Vec<(i32, i32)> {
        let (dflt, vars) = match self.tok_range.get(tid) {
            Some(x) => x,
            None => return vec![(0, 0)],
        };
        let alt = if let Some(base) = owner_id.strip_suffix("_b") {
            format!("{base}_a")
        } else {
            owner_id.to_string()
        };
        for k in [owner_id, alt.as_str()] {
            if let Some(g) = vars.get(k).filter(|g| !g.is_empty()) {
                return g.clone();
            }
        }
        if dflt.is_empty() {
            vec![(0, 0)]
        } else {
            dflt.clone()
        }
    }

    fn token_class(&self, tid: &str) -> u8 {
        match self.tab_tokens.get(tid).map(|s| s.as_str()) {
            Some("melee") => C_MELEE,
            Some("high") => C_HIGH,
            _ => C_ANY,
        }
    }

    fn summon_copies(&self, s: &Value) -> Vec<SmCopy> {
        let dm: HashSet<&str> = s["deployMap"]
            .as_array()
            .map(|a| a.iter().filter_map(|e| e[0].as_str()).collect())
            .unwrap_or_default();
        let field: Vec<String> = s["pieces"]
            .as_array()
            .map(|a| {
                a.iter()
                    .filter(|p| !is_kind(p) && at_of(p).map(|k| dm.contains(k)).unwrap_or(false))
                    .map(uid_str)
                    .collect()
            })
            .unwrap_or_default();
        let mut out = vec![];
        for m in s["summons"].as_array().cloned().unwrap_or_default() {
            if !field.contains(&m.get("own").map(vstr).unwrap_or_default())
                || m.get("sim") == Some(&Value::Bool(false))
            {
                continue;
            }
            let at = at_of(&m).map(|x| x.to_string());
            if let Some(a) = &at {
                if !dm.contains(a.as_str()) {
                    continue;
                }
            }
            let n = m
                .get("n")
                .and_then(|x| x.as_f64())
                .filter(|x| *x != 0.0)
                .unwrap_or(1.0) as i64;
            for j in 0..n.max(1) as usize {
                out.push(SmCopy {
                    uid: m["uid"].clone(),
                    id: pstr(&m, "id").unwrap_or("").to_string(),
                    own: m["own"].clone(),
                    at: at.clone(),
                    j,
                });
            }
        }
        out
    }

    pub(super) fn feats(&self, s: &Value) -> Result<Feats, String> {
        let orig = s["pieces"].as_array().ok_or("error KeyError('pieces')")?;

        let sm_on = s.get("summons").map(|x| !x.is_null()).unwrap_or(false);
        let cps: Vec<SmCopy> = if sm_on { self.summon_copies(s) } else { vec![] };
        let enc: Vec<Value> = if sm_on {
            // 先放场上单位，展开召唤物，再填入整备区，最多编码 24 个槽位。
            let mut v: Vec<Value> = orig
                .iter()
                .filter(|p| at_of(p).is_some())
                .cloned()
                .collect();
            for (ci, c) in cps.iter().enumerate() {
                if c.at.is_none() {
                    v.push(json!({ "uid": ["stack", c.uid, c.j], "id": c.id, "kind": "token", "at": null, "_sm": ci }));
                }
            }
            v.extend(orig.iter().filter(|p| at_of(p).is_none()).cloned());
            v
        } else {
            orig.clone()
        };
        let pieces_all = &enc;
        let sn = pieces_all.len().min(T);
        let pieces = &pieces_all[..sn];
        let fs = 8 + self.nbond + self.ngk;
        let pos_i = |p: Option<&str>| -> usize {
            match p
                .filter(|s| !s.is_empty())
                .unwrap_or("ALL")
                .to_uppercase()
                .as_str()
            {
                "MELEE" => 0,
                "RANGED" => 1,
                _ => 2,
            }
        };

        let mut sid = vec![0usize; sn];
        let mut sf = vec![0f32; sn * fs];
        for (i, p) in pieces.iter().enumerate() {
            let row = &mut sf[i * fs..(i + 1) * fs];
            if is_kind(p) && pstr(p, "kind") != Some("chess") {
                row[0] = 1.0;
                continue;
            }
            let id = pstr(p, "id").unwrap_or("");
            let c = self.chess.get(id);
            let rec = self.rec_of(p);
            sid[i] = match c {
                Some(c) => c.sid,
                None => self.basei.get(id).copied().unwrap_or(0),
            };
            row[1] = p.get("e").and_then(|x| x.as_f64()).unwrap_or(0.0) as f32;
            let t = p
                .get("t")
                .and_then(|x| x.as_f64())
                .filter(|x| *x != 0.0)
                .or_else(|| c.and_then(|c| c.tier).filter(|x| *x != 0.0))
                .unwrap_or(0.0);
            row[2] = (t / 6.0) as f32;
            row[3] = (p
                .get("it")
                .and_then(|x| x.as_array())
                .map(|a| a.len())
                .unwrap_or(0) as f64
                / 3.0) as f32;
            let (position, hitfly, bonds): (Option<String>, bool, Vec<String>) = match rec {
                Some(r) => (
                    r.get("position")
                        .and_then(|x| x.as_str())
                        .map(|s| s.to_string()),
                    truthy(r.get("canHitFly")),
                    strs(r.get("bonds").unwrap_or(&Value::Null)),
                ),
                None => match c {
                    Some(c) => (c.position.clone(), c.hitfly, c.bonds.clone()),
                    None => (None, false, vec![]),
                },
            };
            row[4 + pos_i(position.as_deref())] = 1.0;
            row[7] = if hitfly { 1.0 } else { 0.0 };
            for b in &bonds {
                if let Some(&j) = self.bi.get(b) {
                    row[8 + j] = 1.0;
                }
            }
            if let Some(c) = c {
                for &j in &c.gk {
                    row[8 + self.nbond + j] = 1.0;
                }
            }
        }

        let num = |k: &str| s.get(k).and_then(|x| x.as_f64()).unwrap_or(0.0);
        // 全局输入依次为回合、首领、生命、等级、人口、总层数、隐藏关标记、保留位和各盟约。
        let mut gl = vec![0f32; 8 + 3 * self.nbond];
        gl[0] = (num("round") / 15.0) as f32;
        gl[1] = if truthy(s.get("boss")) { 1.0 } else { 0.0 };
        gl[2] = (num("lp") / 30.0) as f32;
        gl[3] = (num("lvl") / 6.0) as f32;
        gl[4] = (num("cap") / 10.0) as f32;
        gl[5] = (num("actLayers") / 350.0) as f32;
        gl[6] = if truthy(s.get("hidden")) { 1.0 } else { 0.0 };
        if let Some(b) = s.get("bonds").and_then(|x| x.as_object()) {
            for (k, v) in b {
                if let Some(&j) = self.bi.get(k) {
                    let j = 8 + 3 * j;
                    let f = |i: usize| v.get(i).and_then(|x| x.as_f64()).unwrap_or(0.0);
                    gl[j] = (f(0) / 6.0) as f32;
                    gl[j + 1] = (f(1) / 3.0) as f32;
                    gl[j + 2] = (f(2) / 200.0) as f32;
                }
            }
        }
        let mut ecnt = vec![0f32; self.ne];
        if let Some(en) = s["wave"].get("enemies").and_then(|x| x.as_object()) {
            for (k, n) in en {
                if let Some(&j) = self.eki.get(k) {
                    ecnt[j] += n.as_f64().unwrap_or(0.0) as f32;
                }
            }
        }
        for v in ecnt.iter_mut() {
            *v = if *v >= 0.0 && v.fract() == 0.0 && (*v as usize) < self.log1p.len() {
                self.log1p[*v as usize]
            } else {
                (*v as f64).ln_1p() as f32
            };
        }
        let stage_s = pstr(s, "stage").unwrap_or("");
        let stage = self.sti.get(stage_s).copied().unwrap_or(0);
        let bossid = pstr(s, "bossId")
            .and_then(|b| self.bosses.iter().position(|x| x == b))
            .unwrap_or(0);

        let mut dmap: Vec<(i32, u8)> = vec![];
        for e in s["deployMap"]
            .as_array()
            .ok_or("error KeyError('deployMap')")?
        {
            let k = e[0].as_str().ok_or("error bad deployMap")?;
            dmap.push((
                tile_index(k).ok_or("error bad deployMap")?,
                if e[1].as_str() == Some("melee") {
                    T_MELEE
                } else {
                    T_RANGED
                },
            ));
        }
        dmap.sort();
        let mut tpos: HashMap<i32, usize> = HashMap::new();
        for (j, (t, _)) in dmap.iter().enumerate() {
            tpos.insert(*t, j);
        }
        let mut kind = vec![K_PAD; sn];
        let mut pcls = vec![C_ANY; sn];
        let mut rg: Vec<Vec<(i32, i32)>> = vec![vec![(0, 0)]; sn];
        let (mut tok, mut tokd, mut ys, mut ds) = (
            vec![-1i32; sn],
            vec![0i32; sn],
            vec![-1i32; sn],
            vec![0i32; sn],
        );
        for p in &pieces_all[sn..] {
            if at_of(p).is_some() {
                return Err("board piece past slot 24".into());
            }
        }
        let mut ssl: Vec<(usize, usize)> = vec![];
        let mut smid = vec![0usize; sn];
        let mut rows: Vec<Row> = vec![Row::None; sn];
        let id_of_uid = |u: &Value| -> String {
            let us = vstr(u);
            orig.iter()
                .find(|p| uid_str(p) == us)
                .and_then(|p| pstr(p, "id"))
                .unwrap_or("")
                .to_string()
        };
        for (i, p) in pieces.iter().enumerate() {
            let at = at_of(p);
            if is_kind(p) {
                let c = p
                    .get("_sm")
                    .and_then(|x| x.as_u64())
                    .map(|x| x as usize)
                    .or_else(|| {
                        let us = uid_str(p);
                        cps.iter()
                            .position(|c| c.at.is_some() && vstr(&c.uid) == us)
                    });
                let tid = pstr(p, "id").unwrap_or("");
                if sm_on && pstr(p, "kind") == Some("token") {
                    smid[i] = self.sumrow.get(tid).copied().unwrap_or(0);
                }
                if let Some(ci) = c {
                    kind[i] = K_TOKEN;
                    pcls[i] = self.token_class(tid);
                    rg[i] = self.token_range(tid, &id_of_uid(&cps[ci].own));
                    ssl.push((i, ci));
                    rows[i] = Row::Sm(cps[ci].uid.clone());
                    continue;
                }
                kind[i] = if at.is_some() { K_TOKEN } else { K_PAD };
                if let Some(at) = at {
                    rows[i] = Row::Fix(p["uid"].clone(), at.to_string(), pdir(p).to_string());
                    if let Some(&j) = tile_index(at).and_then(|t| tpos.get(&t)) {
                        tok[i] = j as i32;
                        tokd[i] = di(pdir(p)).unwrap_or(1) as i32;
                    }
                }
                continue;
            }
            let at = match at {
                None => {
                    kind[i] = K_BENCH;
                    pcls[i] = self.piece_class(p);
                    rg[i] = self.range_of(p);
                    continue;
                }
                Some(a) => a,
            };
            pcls[i] = self.piece_class(p);
            rg[i] = self.range_of(p);
            let j = match tile_index(at).and_then(|t| tpos.get(&t)) {
                None => {
                    kind[i] = K_TOKEN;
                    rows[i] = Row::Fix(p["uid"].clone(), at.to_string(), pdir(p).to_string());
                    continue;
                }
                Some(&j) => j,
            };
            kind[i] = K_FIELD;
            rows[i] = Row::Op(p["uid"].clone());
            let tc = dmap[j].1;
            let legal = match pcls[i] {
                C_MELEE => tc == T_MELEE,
                C_HIGH => tc == T_RANGED,
                _ => true,
            };
            if !legal {
                pcls[i] = C_ANY;
            }
            ys[i] = j as i32;
            ds[i] = di(pdir(p)).unwrap_or(1) as i32;
        }
        let mut fsl: Vec<usize> = (0..sn).filter(|&i| kind[i] == K_FIELD).collect();
        if fsl.is_empty() {
            return Err("no operator on the board".into());
        }
        let tiles: Vec<i32> = dmap.iter().map(|x| x.0).collect();
        let tcls: Vec<u8> = dmap.iter().map(|x| x.1).collect();
        let nt = tiles.len();
        let p_n = fsl.len();
        let u2s: HashMap<i64, usize> = pieces
            .iter()
            .enumerate()
            .filter_map(|(i, p)| p.get("uid").and_then(|u| u.as_i64()).map(|u| (u, i)))
            .collect();
        let fq = |slot: usize| fsl.iter().position(|&x| x == slot);
        let (mut xm, mut prio, mut pinned): (Option<Vec<bool>>, Vec<bool>, Vec<bool>) =
            (None, vec![false; p_n], vec![false; p_n]);
        for (ti, own, how) in if sm_on {
            vec![]
        } else {
            self.token_owners(pieces_all)
        } {
            if own.is_empty() {
                continue;
            }
            if how == 3 {
                for o in own {
                    if let Some(q) = pieces_all[o]
                        .get("uid")
                        .and_then(|u| u.as_i64())
                        .and_then(|u| u2s.get(&u))
                        .and_then(|&s| fq(s))
                    {
                        pinned[q] = true;
                    }
                }
                continue;
            }
            let o = &pieces_all[own[0]];
            let q = match o
                .get("uid")
                .and_then(|u| u.as_i64())
                .and_then(|u| u2s.get(&u))
                .and_then(|&s| fq(s))
            {
                Some(q) => q,
                None => continue,
            };
            prio[q] = true;
            let x = xm.get_or_insert_with(|| vec![true; p_n * nt * 4]);
            let t = &pieces_all[ti];
            let (tr, tc) = rc_of(at_of(t).unwrap()).unwrap_or((-99, -99));
            let tid = pstr(t, "id").unwrap_or("");
            let inside = self.tok_inside.contains(tid);
            for j in 0..nt {
                let (r, c) = (tiles[j].div_euclid(NC), tiles[j].rem_euclid(NC));
                for d in 0..4 {
                    if self
                        .owner_cells(pstr(o, "id").unwrap_or(""), tid, r, c, DIRS[d])
                        .contains(&(tr, tc))
                        != inside
                    {
                        x[(q * nt + j) * 4 + d] = false;
                    }
                }
            }
        }

        // 地面路线覆盖数、最大进度和空中路线覆盖数按训练输入舍入到半精度。
        let mut m = vec![[0f32; 3]; G + 1];
        for r in s["wave"]
            .get("routes")
            .and_then(|x| x.as_array())
            .cloned()
            .unwrap_or_default()
        {
            if !truthy(Some(&r)) || r.as_object().map(|o| o.is_empty()).unwrap_or(false) {
                continue;
            }
            let tl = self.route_tiles(stage_s, &r)?;
            let l = (tl.len() as i64 - 1).max(1) as f64;
            let fly = pstr(&r, "m") == Some("FLY");
            for (k, &(a, b)) in tl.iter().enumerate() {
                if !(0..NR).contains(&a) || !(0..NC).contains(&b) {
                    continue;
                }
                let i = (a * NC + b) as usize;
                if fly {
                    m[i][2] += 1.0;
                } else {
                    m[i][0] += 1.0;
                    let v = k as f64 / l;
                    if v > m[i][1] as f64 {
                        m[i][1] = v as f32;
                    }
                }
            }
        }
        for row in m.iter_mut() {
            for v in row.iter_mut() {
                *v = half::f16::from_f32(*v).to_f32();
            }
        }

        // 卫戍收益矩阵按场上干员顺序建立，召唤物对应的行列稍后补零。
        let (lpv, lpk) = {
            let lt = &self.lp;
            let units: Vec<crate::lpfeat::LpUnit> = fsl
                .iter()
                .map(|&i| {
                    let p = &pieces[i];
                    crate::lpfeat::LpUnit {
                        form: pstr(p, "id").unwrap_or("").to_string(),
                        t: p.get("t").and_then(|x| x.as_f64()).filter(|x| *x != 0.0),
                        items: strs(p.get("it").unwrap_or(&Value::Null)),
                        rec_bonds: self
                            .rec_of(p)
                            .map(|r| strs(r.get("bonds").unwrap_or(&Value::Null))),
                    }
                })
                .collect();
            let round = if truthy(s.get("round")) {
                s["round"].as_f64().unwrap_or(1.0) as i64
            } else {
                1
            };
            let kind = if truthy(s.get("hidden")) {
                "hidden"
            } else if truthy(s.get("boss")) {
                "final"
            } else {
                "normal"
            };
            let (v, hk) = crate::lpfeat::pair_table(lt, &units, s.get("bonds"), round, kind);
            (crate::lpfeat::scaled(&v, &hk), hk)
        };

        let (mut lpv, mut lpk) = (lpv, lpk);
        let nop = fsl.len();
        let pt = nop + ssl.len();
        let (mut late, mut sm_own, mut sm_rule, mut sm_grid) = (
            vec![false; pt],
            vec![-1i32; pt],
            vec![0u8; pt],
            vec![vec![]; pt],
        );
        if sm_on {
            for (k, &(_, ci)) in ssl.iter().enumerate() {
                let q = nop + k;
                let c = &cps[ci];
                late[q] = true;
                let os = c
                    .own
                    .as_i64()
                    .and_then(|u| u2s.get(&u))
                    .and_then(|&sl| fsl[..nop].iter().position(|&x| x == sl))
                    .ok_or("error summoner without a slot")?;
                sm_own[q] = os as i32;
                sm_rule[q] = if self.tok_inside.contains(&c.id) {
                    1
                } else if self.tok_outside.contains(&c.id) {
                    2
                } else {
                    0
                };
                if sm_rule[q] != 0 {
                    let mut g: Vec<(i32, i32)> = if c.id == self.adj_token {
                        vec![(0, 1), (1, 0), (0, -1), (-1, 0)]
                    } else {
                        self.tab_chess
                            .get(&id_of_uid(&c.own))
                            .map(|x| x.owner.clone())
                            .unwrap_or_default()
                    };
                    g.truncate(KO);
                    sm_grid[q] = g;
                }
            }
            fsl.extend(ssl.iter().map(|x| x.0));
            prio = vec![false; pt];
            pinned = vec![false; pt];
            if !lpk.is_empty() {
                let mut v2 = vec![0f32; pt * pt];
                for h in 0..nop {
                    for w in 0..nop {
                        v2[h * pt + w] = lpv[h * nop + w];
                    }
                }
                lpv = v2;
                lpk.resize(pt, 0);
            }
        }
        Ok(Feats {
            sn,
            sid,
            sf,
            kind,
            pcls,
            rg,
            tok,
            tokd,
            ys,
            ds,
            gl,
            ecnt,
            stage,
            bossid,
            tiles,
            tcls,
            route: m,
            fsl,
            xm,
            prio,
            pinned,
            lpv,
            lpk,
            sm_on,
            late,
            sm_own,
            sm_rule,
            sm_grid,
            smid,
            rows,
        })
    }
}
