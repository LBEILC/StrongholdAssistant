// 移植自 AlphaArk v0.3.1 engine/src/gen.rs（GPL-3.0-or-later）。
// 2026-12-23 修改，详见 README.md。
//! 贪心解码，每步选择联合概率最高的单位、格子和朝向。
use super::*;
use kernel::*;
struct Ctx<'a> {
    f: &'a Feats,

    fpcls: Vec<u8>,
    geo: Vec<f32>,

    lut: Vec<usize>,

    ter: Vec<usize>,
}
struct StepOut {
    sel: Vec<bool>,
    lpp: Vec<f32>,

    rows: Vec<Vec<(u32, f32)>>,
}

fn logsigmoid(x: f32) -> f32 {
    x.min(0.0) - (-(x.abs())).exp().ln_1p()
}

const O8: [(i32, i32); 8] = [
    (-1, -1),
    (-1, 0),
    (-1, 1),
    (0, -1),
    (0, 1),
    (1, -1),
    (1, 0),
    (1, 1),
];

impl Model {
    fn ctx<'a>(&self, f: &'a Feats) -> Ctx<'a> {
        let nt = f.tiles.len();
        let fpcls: Vec<u8> = f.fsl.iter().map(|&s| f.pcls[s]).collect();
        let mut geo = vec![0f32; f.fsl.len() * nt * 4 * GEO];
        for (p, &s) in f.fsl.iter().enumerate() {
            let off = &f.rg[s];
            let n = off.len();
            for j in 0..nt {
                let (tr, tc) = (f.tiles[j] / NC, f.tiles[j] % NC);
                let sv = f.route[f.tiles[j] as usize];
                for d in 0..4 {
                    let (mut cov_g, mut wsum, mut prog, mut cov_f) = (0f32, 0f32, 0f32, 0f32);
                    for &(dr, dc) in off {
                        let (a, b) = match d {
                            0 => (dc, -dr),
                            1 => (dr, dc),
                            2 => (-dc, dr),
                            _ => (-dr, -dc),
                        };
                        let (rr, cc) = (tr + a, tc + b);
                        if !(0..NR).contains(&rr) || !(0..NC).contains(&cc) {
                            continue;
                        }
                        let v = f.route[(rr * NC + cc) as usize];
                        if v[0] > 0.0 {
                            cov_g += 1.0;
                        }
                        wsum += v[0];
                        if v[1] > prog {
                            prog = v[1];
                        }
                        if v[2] > 0.0 {
                            cov_f += 1.0;
                        }
                    }
                    let g =
                        &mut geo[((p * nt + j) * 4 + d) * GEO..((p * nt + j) * 4 + d + 1) * GEO];
                    g.copy_from_slice(&[
                        cov_g / 8.0,
                        wsum / 16.0,
                        prog,
                        cov_f / 8.0,
                        if sv[0] > 0.0 { 1.0 } else { 0.0 },
                        sv[1],
                        n as f32 / 20.0,
                    ]);
                }
            }
        }
        let mut lut = vec![nt; G + 1];
        for (j, &t) in f.tiles.iter().enumerate() {
            lut[t as usize] = j;
        }
        let ter: Vec<usize> = f
            .tiles
            .iter()
            .map(|&t| self.tab.terrain[f.stage][t as usize] as usize)
            .collect();
        Ctx {
            f,
            fpcls,
            geo,
            lut,
            ter,
        }
    }

    /// 每步从当前落位重算全局、干员和部署格特征，再得到合法动作的对数概率。
    fn step(&self, c: &Ctx, cur_t: &[i32], cur_d: &[i32]) -> StepOut {
        let n = &self.net;
        let f = c.f;
        let (d, sn, nt, pn) = (n.d, f.sn, f.tiles.len(), f.fsl.len());
        let placed = |s: usize| cur_t[s] >= 0;
        let rcd = |s: usize| -> (i32, i32, i32) {
            if placed(s) {
                let b = f.tiles[cur_t[s] as usize];
                (b / NC, b % NC, cur_d[s])
            } else {
                (NR, NC, 4)
            }
        };

        let pin = n.piece_in.0.i();
        let mut px = vec![0f32; sn * pin];
        for s in 0..sn {
            let row = &mut px[s * pin..(s + 1) * pin];
            let (r, cc, dd) = rcd(s);
            let mut o = 0;
            let mut put = |v: &[f32]| {
                row[o..o + v.len()].copy_from_slice(v);
                o += v.len();
            };
            put(&n.idemb[f.sid[s].min(n.nb - 1) * 32..][..32]);
            put(&f.sf[s * n.fs..(s + 1) * n.fs]);
            put(&n.kemb[f.kind[s] as usize * 8..][..8]);
            put(&n.pclsemb[f.pcls[s] as usize * 8..][..8]);
            put(&[if placed(s) { 1.0 } else { 0.0 }]);
            put(&n.remb[r as usize * 16..][..16]);
            put(&n.cemb[cc as usize * 16..][..16]);
            put(&n.demb[dd as usize * 8..][..8]);
            if let Some(p) = f.fsl.iter().position(|&x| x == s) {
                if placed(s) {
                    let g = ((p * nt + cur_t[s] as usize) * 4 + cur_d[s] as usize) * GEO;
                    put(&c.geo[g..g + GEO]);
                }
            }
        }
        let nn = 1 + sn + nt;
        let mut x = vec![0f32; nn * d];
        {
            let mut h1 = vec![0f32; sn * d];
            gemm(&px, sn, &n.piece_in.0.w, Some(&n.piece_in.0.b), &mut h1);
            activate(&mut h1);
            gemm(
                &h1,
                sn,
                &n.piece_in.1.w,
                Some(&n.piece_in.1.b),
                &mut x[d..(1 + sn) * d],
            );
        }

        if f.sm_on {
            let se = &n.sumemb;
            for s in 0..sn {
                if f.smid[s] != 0 {
                    for (v, w) in x[(1 + s) * d..(2 + s) * d]
                        .iter_mut()
                        .zip(&se[f.smid[s] * d..(f.smid[s] + 1) * d])
                    {
                        *v += *w;
                    }
                }
            }
        }

        let mut slot_at = vec![usize::MAX; nt];
        for s in 0..sn {
            if placed(s) {
                slot_at[cur_t[s] as usize] = s;
            }
        }

        let mut lfr = Vec::new();
        let inv: Vec<usize> = (0..sn)
            .map(|s| f.fsl.iter().position(|&x| x == s).unwrap_or(pn))
            .collect();
        let vv = |h: usize, w: usize| -> f32 {
            if w < pn {
                f.lpv[h * pn + w]
            } else {
                0.0
            }
        };
        let occ_at = |rr: i32, cc: i32| -> usize {
            if !(0..NR).contains(&rr) || !(0..NC).contains(&cc) {
                return pn;
            }
            let tj = c.lut[(rr * NC + cc) as usize];
            if tj >= nt {
                return pn;
            }
            match slot_at[tj] {
                usize::MAX => pn,
                s => inv[s],
            }
        };
        let g_hold = |p: usize, j: usize, dd: usize| -> f32 {
            let (tr, tc) = (f.tiles[j] / NC, f.tiles[j] % NC);
            match f.lpk[p] {
                1 => vv(p, occ_at(tr + DVEC[dd].0, tc + DVEC[dd].1)),
                2 => vv(p, occ_at(tr - DVEC[dd].0, tc - DVEC[dd].1)),
                3 => {
                    let mut a = vv(p, occ_at(tr + O8[0].0, tc + O8[0].1));
                    for &(dr, dc) in &O8[1..] {
                        a += vv(p, occ_at(tr + dr, tc + dc));
                    }
                    a
                }
                _ => 0.0,
            }
        };

        // 按已落位的特性持有者顺序累加每个候选格对目标的收益。
        let mut tgt = vec![0f32; pn * nt];
        {
            let mut reach: Vec<Vec<usize>> = vec![vec![]; pn];
            for (h, tiles) in reach.iter_mut().enumerate() {
                let s = f.fsl[h];
                if !placed(s) || f.lpk[h] == 0 {
                    continue;
                }
                let b = f.tiles[cur_t[s] as usize];
                let (hr, hc) = (b / NC, b % NC);
                let dv = DVEC[cur_d[s].clamp(0, 3) as usize];
                let cells: Vec<(i32, i32)> = match f.lpk[h] {
                    1 => vec![(hr + dv.0, hc + dv.1)],
                    2 => vec![(hr - dv.0, hc - dv.1)],
                    _ => O8.iter().map(|o| (hr + o.0, hc + o.1)).collect(),
                };
                for (rr, cc) in cells {
                    if !(0..NR).contains(&rr) || !(0..NC).contains(&cc) {
                        continue;
                    }
                    let tj = c.lut[(rr * NC + cc) as usize];
                    if tj < nt {
                        tiles.push(tj);
                    }
                }
            }
            for p in 0..pn {
                for j in 0..nt {
                    let mut a = 0f32;
                    for (h, tiles) in reach.iter().enumerate() {
                        if tiles.contains(&j) {
                            a += vv(h, p);
                        }
                    }
                    tgt[p * nt + j] = a;
                }
            }

            let mut fsv = vec![0f32; sn * 4];
            for s in 0..sn {
                let p = inv[s];
                if p >= pn {
                    continue;
                }
                let (mut bh, mut bt) = (0f32, 0f32);
                for q in 0..pn {
                    if vv(p, q) > bh {
                        bh = vv(p, q);
                    }
                    if vv(q, p) > bt {
                        bt = vv(q, p);
                    }
                }
                let (rh, rt) = if placed(s) {
                    let j = cur_t[s] as usize;
                    (g_hold(p, j, cur_d[s] as usize), tgt[p * nt + j])
                } else {
                    (0.0, 0.0)
                };
                fsv[s * 4..s * 4 + 4].copy_from_slice(&[bh, bt, rh, rt]);
            }
            let mut lppz = vec![0f32; sn * d];
            gemm(&fsv, sn, &n.lpp, None, &mut lppz);
            for (v, w) in x[d..(1 + sn) * d].iter_mut().zip(&lppz) {
                *v += *w;
            }
        }

        // 部署格包含占用、正对和背对该格的棋子数量。
        let mut occ = vec![0f32; nt];
        let mut into = vec![0f32; nt];
        let mut back = vec![0f32; nt];
        for s in 0..sn {
            if !placed(s) {
                continue;
            }
            occ[cur_t[s] as usize] += 1.0;
            let (r, cc, dd) = rcd(s);
            let dv = DVEC[dd.clamp(0, 3) as usize];
            let fb = (r + dv.0) * NC + (cc + dv.1);
            let bb = (r - dv.0) * NC + (cc - dv.1);
            for j in 0..nt {
                if f.tiles[j] == fb {
                    into[j] += 1.0;
                }
                if f.tiles[j] == bb {
                    back[j] += 1.0;
                }
            }
        }
        let tin = n.tile_in.0.i();
        let mut tx = vec![0f32; nt * tin];
        for j in 0..nt {
            let row = &mut tx[j * tin..(j + 1) * tin];
            let (tr, tc) = (f.tiles[j] / NC, f.tiles[j] % NC);
            let rt = f.route[f.tiles[j] as usize];
            row[..16].copy_from_slice(&n.remb[tr as usize * 16..][..16]);
            row[16..32].copy_from_slice(&n.cemb[tc as usize * 16..][..16]);
            row[32..40].copy_from_slice(&n.clsemb[f.tcls[j] as usize * 8..][..8]);
            row[40..46].copy_from_slice(&[
                rt[0] / 8.0,
                rt[1],
                rt[2] / 8.0,
                occ[j],
                into[j],
                back[j],
            ]);
        }
        {
            let mut h1 = vec![0f32; nt * d];
            gemm(&tx, nt, &n.tile_in.0.w, Some(&n.tile_in.0.b), &mut h1);
            activate(&mut h1);
            gemm(
                &h1,
                nt,
                &n.tile_in.1.w,
                Some(&n.tile_in.1.b),
                &mut x[(1 + sn) * d..],
            );
        }

        {
            let te = &n.teremb;
            for j in 0..nt {
                for (v, w) in x[(1 + sn + j) * d..(2 + sn + j) * d]
                    .iter_mut()
                    .zip(&te[c.ter[j] * d..(c.ter[j] + 1) * d])
                {
                    *v += *w;
                }
            }
        }

        // 落位分支使用编码器之前的地形特征，必须在加类型嵌入之前保存。
        let ht0 = x[(1 + sn) * d..].to_vec();

        {
            let npl = f.fsl.iter().filter(|&&s| placed(s)).count();
            let mut gx = Vec::with_capacity(n.glob_in.0.i());
            gx.extend_from_slice(&f.gl);
            gx.extend_from_slice(&f.ecnt);
            gx.extend_from_slice(&n.semb[f.stage.min(15) * 16..][..16]);
            gx.extend_from_slice(&n.bemb[f.bossid.min(19) * 16..][..16]);
            gx.push(pn as f32 / 10.0);
            gx.push(npl as f32 / 10.0);
            let mut h1 = vec![0f32; d];
            gemm(&gx, 1, &n.glob_in.0.w, Some(&n.glob_in.0.b), &mut h1);
            activate(&mut h1);
            gemm(&h1, 1, &n.glob_in.1.w, Some(&n.glob_in.1.b), &mut x[..d]);
        }
        for t in 0..nn {
            let ty = if t == 0 {
                0
            } else if t <= sn {
                1
            } else {
                2
            };
            for (v, w) in x[t * d..(t + 1) * d]
                .iter_mut()
                .zip(&n.typ[ty * d..(ty + 1) * d])
            {
                *v += *w;
            }
        }

        let (hd, nh) = (d / n.heads, n.heads);
        let inv = (1.0f64 / (hd as f32).sqrt() as f64) as f32;
        let mut a = vec![0f32; nn * d];
        // 前置归一化的多头注意力和两层前馈网络，每层保留残差。
        let mut qkv = vec![0f32; nn * 3 * d];
        let mut ctxv = vec![0f32; nn * d];
        let mut o = vec![0f32; nn * d];
        let mut ff = vec![0f32; nn * 4 * d];
        let (mut qh, mut kt, mut vh, mut sc, mut ch) = (
            vec![0f32; nn * hd],
            vec![0f32; hd * nn],
            vec![0f32; nn * hd],
            vec![0f32; nn * nn],
            vec![0f32; nn * hd],
        );
        for l in &n.layers {
            layer_norm(&x, nn, &l.ln1, &mut a);
            gemm(&a, nn, &l.qkv.w, Some(&l.qkv.b), &mut qkv);
            for h in 0..nh {
                for t in 0..nn {
                    for e in 0..hd {
                        qh[t * hd + e] = qkv[t * 3 * d + h * hd + e] * inv;
                        kt[e * nn + t] = qkv[t * 3 * d + d + h * hd + e];
                        vh[t * hd + e] = qkv[t * 3 * d + 2 * d + h * hd + e];
                    }
                }
                let kp = Packed::from_kxo(&kt, hd, nn);
                gemm(&qh, nn, &kp, None, &mut sc);
                for t in 0..nn {
                    softmax_row(&mut sc[t * nn..(t + 1) * nn]);
                }
                let vp = Packed::from_kxo(&vh, nn, hd);
                gemm(&sc, nn, &vp, None, &mut ch);
                for t in 0..nn {
                    ctxv[t * d + h * hd..t * d + (h + 1) * hd]
                        .copy_from_slice(&ch[t * hd..(t + 1) * hd]);
                }
            }
            gemm(&ctxv, nn, &l.out.w, Some(&l.out.b), &mut o);
            for (xv, ov) in x.iter_mut().zip(&o) {
                *xv += *ov;
            }
            layer_norm(&x, nn, &l.ln2, &mut a);
            gemm(&a, nn, &l.ff1.w, Some(&l.ff1.b), &mut ff);
            for v in ff.iter_mut() {
                if *v < 0.0 {
                    *v = 0.0;
                }
            }
            gemm(&ff, nn, &l.ff2.w, Some(&l.ff2.b), &mut o);
            for (xv, ov) in x.iter_mut().zip(&o) {
                *xv += *ov;
            }
        }
        let mut h = vec![0f32; nn * d];
        layer_norm(&x, nn, &n.norm, &mut h);
        let hg = &h[..d];
        let hp = |s: usize| &h[(1 + s) * d..(2 + s) * d];

        let free: Vec<bool> = occ.iter().map(|&v| v < 0.5).collect();

        // -1 表示尚未选择，-2 表示已决定留在整备区。
        let remaining: Vec<bool> = f.fsl.iter().map(|&s| cur_t[s] == -1).collect();

        let rmask: Vec<Option<Vec<bool>>> = (0..pn)
            .map(|p| {
                if !f.sm_on || f.sm_rule[p] == 0 {
                    return None;
                }
                let mut inr = vec![false; nt];
                let os = f.fsl[f.sm_own[p] as usize];
                if placed(os) {
                    let b = f.tiles[cur_t[os] as usize];
                    let dn = DIRS[cur_d[os].clamp(0, 3) as usize];
                    for &(dr, dc) in &f.sm_grid[p] {
                        let (a, b2) = rot(dr, dc, dn);
                        let (rr, cc) = (b / NC + a, b % NC + b2);
                        if !(0..NR).contains(&rr) || !(0..NC).contains(&cc) {
                            continue;
                        }
                        let tj = c.lut[(rr * NC + cc) as usize];
                        if tj < nt {
                            inr[tj] = true;
                        }
                    }
                }
                Some(if f.sm_rule[p] == 1 {
                    inr
                } else {
                    inr.iter().map(|x| !x).collect()
                })
            })
            .collect();
        let legal = |p: usize, j: usize, dd: usize| -> bool {
            let (pc, tc) = (c.fpcls[p], f.tcls[j]);
            let comp = (pc == 1 && tc > 0) || (pc == 0 && tc == 1) || (pc == 2 && tc == 2);
            comp && free[j]
                && remaining[p]
                && rmask[p].as_ref().map(|m| m[j]).unwrap_or(true)
                && f.xm
                    .as_ref()
                    .map(|x| x[(p * nt + j) * 4 + dd])
                    .unwrap_or(true)
        };
        let has: Vec<bool> = (0..pn)
            .map(|p| remaining[p] && (0..nt).any(|j| (0..4).any(|dd| legal(p, j, dd))))
            .collect();
        let late = |p: usize| f.sm_on && f.late[p];

        let mut sel: Vec<bool> = (0..pn)
            .map(|p| remaining[p] && (has[p] || late(p)))
            .collect();
        if (0..pn).any(|p| sel[p] && f.prio[p]) {
            for (allowed, &priority) in sel.iter_mut().zip(&f.prio) {
                *allowed &= priority;
            }
        }
        if f.sm_on && (0..pn).any(|p| sel[p] && !f.late[p]) {
            for (allowed, &late) in sel.iter_mut().zip(&f.late) {
                *allowed &= !late;
            }
        }
        let sp: Vec<usize> = (0..pn).filter(|&p| sel[p]).collect();
        if sp.is_empty() {
            return StepOut {
                sel,
                lpp: vec![NEG; pn],
                rows: vec![vec![]; pn],
            };
        }

        // 先算选择干员的对数概率，再算选中该干员时各合法位置与朝向的条件概率。
        let mut plog = vec![NEG; pn];
        {
            let mut hin = vec![0f32; sp.len() * 2 * d];
            for (q, &p) in sp.iter().enumerate() {
                hin[q * 2 * d..q * 2 * d + d].copy_from_slice(hp(f.fsl[p]));
                hin[q * 2 * d + d..(q + 1) * 2 * d].copy_from_slice(hg);
            }
            let mut h1 = vec![0f32; sp.len() * d];
            gemm(
                &hin,
                sp.len(),
                &n.piece_head.0.w,
                Some(&n.piece_head.0.b),
                &mut h1,
            );
            activate(&mut h1);
            let mut out = vec![0f32; sp.len()];
            gemm(
                &h1,
                sp.len(),
                &n.piece_head.1.w,
                Some(&n.piece_head.1.b),
                &mut out,
            );
            for (q, &p) in sp.iter().enumerate() {
                plog[p] = out[q];
            }
        }
        let spl: Vec<f32> = sp.iter().map(|&p| plog[p]).collect();
        let (pm, pz) = log_norm(&spl);
        let lpp: Vec<f32> = (0..pn)
            .map(|p| if sel[p] { (plog[p] - pm) - pz } else { NEG })
            .collect();

        let dh = n.dh;
        let mut pu = vec![0f32; sp.len() * dh];
        {
            let mut hin = vec![0f32; sp.len() * d];
            for (q, &p) in sp.iter().enumerate() {
                hin[q * d..(q + 1) * d].copy_from_slice(hp(f.fsl[p]));
            }
            gemm(&hin, sp.len(), &n.pu.w, Some(&n.pu.b), &mut pu);
        }
        let mut tv = vec![0f32; nt * dh];
        gemm(&ht0, nt, &n.tv.w, Some(&n.tv.b), &mut tv);
        let mut gc = vec![0f32; dh];
        gemm(hg, 1, &n.gc.w, Some(&n.gc.b), &mut gc);

        let mut frs = vec![0f32; (sn + 1) * dh];
        let mut bhs = vec![0f32; (sn + 1) * dh];
        gemm(
            &h[d..(1 + sn) * d],
            sn,
            &n.fr.w,
            Some(&n.fr.b),
            &mut frs[..sn * dh],
        );
        gemm(
            &h[d..(1 + sn) * d],
            sn,
            &n.bh.w,
            Some(&n.bh.b),
            &mut bhs[..sn * dh],
        );
        {
            let z = vec![0f32; d];
            gemm(&z, 1, &n.fr.w, Some(&n.fr.b), &mut frs[sn * dh..]);
            gemm(&z, 1, &n.bh.w, Some(&n.bh.b), &mut bhs[sn * dh..]);
        }
        let nb = |j: usize, dd: usize, sign: i32| -> usize {
            let (rr, cc) = (
                f.tiles[j] / NC + sign * DVEC[dd].0,
                f.tiles[j] % NC + sign * DVEC[dd].1,
            );
            if !(0..NR).contains(&rr) || !(0..NC).contains(&cc) {
                return sn;
            }
            let tj = c.lut[(rr * NC + cc) as usize];
            if tj >= nt {
                return sn;
            }
            let s = slot_at[tj];
            if s == usize::MAX {
                sn
            } else {
                s
            }
        };
        // 按干员、格子和朝向枚举，严格大于才替换最优项，确保同分时沿用首项。
        let mut ent: Vec<(usize, u32)> = vec![];
        let mut nbs: Vec<(usize, usize)> = vec![];
        let mut gf: Vec<f32> = vec![];
        for (q, &p) in sp.iter().enumerate() {
            for j in 0..nt {
                for dd in 0..4 {
                    if !legal(p, j, dd) {
                        continue;
                    }
                    ent.push((q, (j * 4 + dd) as u32));
                    let (sf_, sb) = (nb(j, dd, 1), nb(j, dd, -1));
                    nbs.push((sf_, sb));
                    gf.extend_from_slice(&c.geo[((p * nt + j) * 4 + dd) * GEO..][..GEO]);
                    gf.push(if sf_ < sn { 1.0 } else { 0.0 });
                    gf.push(if sb < sn { 1.0 } else { 0.0 });
                    lfr.extend_from_slice(&[g_hold(p, j, dd), tgt[p * nt + j]]);
                }
            }
        }
        let mut gg = vec![0f32; ent.len() * dh];
        gemm(&gf, ent.len(), &n.gg.w, Some(&n.gg.b), &mut gg);
        let mut lpgz = vec![0f32; ent.len() * dh];
        gemm(&lfr, ent.len(), &n.lpg, None, &mut lpgz);
        // 保持上游各分量的相加次序，避免近似同分时的舍入误差改变选择。
        let mut z = vec![0f32; ent.len() * dh];
        for (i, &(q, td)) in ent.iter().enumerate() {
            let (j, dd) = (td as usize / 4, td as usize % 4);
            let (sf_, sb) = nbs[i];
            let zr = &mut z[i * dh..(i + 1) * dh];
            for e in 0..dh {
                let v = pu[q * dh + e] + tv[j * dh + e];
                let v = v + gg[i * dh + e];
                let v = v + lpgz[i * dh + e];
                let v = v + n.dd[dd * dh + e];
                let v = v + (frs[sf_ * dh + e] + bhs[sb * dh + e]);
                zr[e] = v + gc[e];
            }
        }
        let nr = ent.len();
        let mut zl = vec![0f32; nr * dh];
        layer_norm(&z, nr, &n.ph_ln, &mut zl);
        activate(&mut zl);
        let mut z2 = vec![0f32; nr * dh];
        gemm(&zl, nr, &n.ph2.w, Some(&n.ph2.b), &mut z2);
        activate(&mut z2);
        let mut ll = vec![0f32; nr];
        gemm(&z2, nr, &n.ph4.w, Some(&n.ph4.b), &mut ll);
        let mut rows: Vec<Vec<(u32, f32)>> = vec![vec![]; pn];

        let mut i0 = 0;
        while i0 < nr {
            let q = ent[i0].0;
            let mut i1 = i0;
            while i1 < nr && ent[i1].0 == q {
                i1 += 1;
            }
            let (m, lz) = log_norm(&ll[i0..i1]);
            rows[sp[q]] = (i0..i1).map(|i| (ent[i].1, (ll[i] - m) - lz)).collect();

            i0 = i1;
        }

        if f.sm_on {
            // 召唤物可选择不落位，门控概率在合法位置与整备区间分配。
            let gate = &n.gate;
            let lp: Vec<usize> = sp.iter().copied().filter(|&p| f.late[p]).collect();
            if !lp.is_empty() {
                let mut hin = vec![0f32; lp.len() * 2 * d];
                for (q, &p) in lp.iter().enumerate() {
                    hin[q * 2 * d..q * 2 * d + d].copy_from_slice(hp(f.fsl[p]));
                    hin[q * 2 * d + d..(q + 1) * 2 * d].copy_from_slice(hg);
                }
                let mut out = vec![0f32; lp.len()];
                gemm(&hin, lp.len(), &gate.w, Some(&gate.b), &mut out);
                for (q, &p) in lp.iter().enumerate() {
                    let g = out[q];

                    let (lgf, lgs) = if has[p] {
                        (logsigmoid(g), logsigmoid(-g))
                    } else {
                        (NEG, 0.0)
                    };
                    for e in rows[p].iter_mut() {
                        e.1 += lgf;
                    }
                    rows[p].push(((nt * 4) as u32, lgs));
                }
            }
        }
        StepOut { sel, lpp, rows }
    }

    pub(super) fn decode(&self, f: &Feats) -> Option<(Vec<i32>, Vec<i32>)> {
        let c = self.ctx(f);
        let (sn, pn) = (f.sn, f.fsl.len());
        let mut cur_t: Vec<i32> = (0..sn)
            .map(|s| if f.kind[s] == K_TOKEN { f.tok[s] } else { -1 })
            .collect();
        let mut cur_d: Vec<i32> = (0..sn)
            .map(|s| if f.kind[s] == K_TOKEN { f.tokd[s] } else { 0 })
            .collect();
        for (q, &s) in f.fsl.iter().enumerate() {
            if f.pinned[q] {
                cur_t[s] = f.ys[s];
                cur_d[s] = f.ds[s];
            }
        }
        for _ in 0..pn {
            let so = self.step(&c, &cur_t, &cur_d);
            if !so.sel.iter().any(|x| *x) {
                break;
            }
            let (i, td) = {
                let (mut best, mut bi, mut bt) = (f32::NEG_INFINITY, 0usize, 0u32);
                for p in 0..pn {
                    if !so.sel[p] {
                        continue;
                    }
                    for &(td, l) in &so.rows[p] {
                        let v = so.lpp[p] + l;
                        if v > best {
                            best = v;
                            bi = p;
                            bt = td;
                        }
                    }
                }
                if !best.is_finite() {
                    return None;
                }
                (bi, bt)
            };
            let s = f.fsl[i];
            if td as usize >= f.tiles.len() * 4 {
                cur_t[s] = -2;
                cur_d[s] = 0;
            } else {
                cur_t[s] = (td / 4) as i32;
                cur_d[s] = (td % 4) as i32;
            }
        }
        Some((cur_t, cur_d))
    }
}
