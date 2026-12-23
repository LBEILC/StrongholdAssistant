// 移植自 AlphaArk v0.3.1 engine/src/gen.rs（GPL-3.0-or-later）。
// 2026-12-23 修改，详见 README.md。
//! 读取固定权重和模型配套表。
use super::*;
impl Model {
    /// 宿主已核对摘要。这里只接受固定版的头部长度、拓扑与连续张量，分配大小不取自文件。
    pub fn load(path: &str) -> Option<Self> {
        use std::io::Read;
        let mut file = std::fs::File::open(path).ok()?;
        const FILE_SIZE: usize = 9_562_883;
        if file.metadata().ok()?.len() != FILE_SIZE as u64 {
            return None;
        }
        let mut bytes = vec![0; FILE_SIZE];
        file.read_exact(&mut bytes).ok()?;
        let hl = 650_119;
        if &bytes[..8] != b"SHGENRS4" || bytes[8..16] != (hl as u64).to_le_bytes() {
            return None;
        }
        let head: Value = serde_json::from_slice(&bytes[16..16 + hl]).ok()?;
        let floats: Vec<f32> = bytes[16 + hl..]
            .chunks_exact(4)
            .map(|c| f32::from_le_bytes(c.try_into().unwrap()))
            .collect();
        if floats.iter().any(|v| !v.is_finite()) {
            return None;
        }
        let cfg = &head["cfg"];
        let (d, heads, dh, fs, fg, fe, nb, nl) = (192, 6, 96, 99, 86, 343, 159, 4);
        for (k, v) in [
            ("d", d),
            ("heads", heads),
            ("dh", dh),
            ("FS", fs),
            ("FG", fg),
            ("FE", fe),
            ("NB", nb),
            ("L", nl),
            ("cond_start", 0),
            ("terrain", 16),
            ("lp", 1),
            ("summon", 1),
        ] {
            if cfg[k] != v {
                return None;
            }
        }
        let mut tens = HashMap::new();
        let mut offset = 0usize;
        for t in head["tensors"].as_array()? {
            let shape: Vec<usize> = serde_json::from_value(t[1].clone()).ok()?;
            let count = shape.iter().try_fold(1usize, |n, &v| n.checked_mul(v))?;
            if t[2] != offset
                || tens
                    .insert(
                        t[0].as_str()?,
                        (shape, floats.get(offset..offset.checked_add(count)?)?),
                    )
                    .is_some()
            {
                return None;
            }
            offset += count;
        }
        if offset != floats.len() || tens.len() != 101 {
            return None;
        }
        let get = |name: &str, shape: &[usize]| -> Option<&[f32]> {
            let (s, v) = tens.get(name)?;
            (s == shape).then_some(*v)
        };
        let lin = |name: &str, i: usize, o: usize| {
            Some(Lin {
                w: Packed::from_oxk(get(&format!("{}.weight", name), &[o, i])?, o, i),
                b: get(&format!("{}.bias", name), &[o])?.to_vec(),
            })
        };
        let ln = |name: &str, n: usize| {
            Some(Ln {
                g: get(&format!("{}.weight", name), &[n])?.to_vec(),
                b: get(&format!("{}.bias", name), &[n])?.to_vec(),
            })
        };
        let mut layers = Vec::new();
        for l in 0..nl {
            let p = format!("enc.layers.{}", l);
            layers.push(Layer {
                ln1: ln(&format!("{}.norm1", p), d)?,
                qkv: Lin {
                    w: Packed::from_oxk(
                        get(&format!("{}.self_attn.in_proj_weight", p), &[3 * d, d])?,
                        3 * d,
                        d,
                    ),
                    b: get(&format!("{}.self_attn.in_proj_bias", p), &[3 * d])?.to_vec(),
                },
                out: lin(&format!("{}.self_attn.out_proj", p), d, d)?,
                ln2: ln(&format!("{}.norm2", p), d)?,
                ff1: lin(&format!("{}.linear1", p), d, 4 * d)?,
                ff2: lin(&format!("{}.linear2", p), 4 * d, d)?,
            });
        }
        let pin = 32 + fs + 8 + 8 + 1 + 16 + 16 + 8 + GEO;
        let net = Net {
            d,
            heads,
            dh,
            fs,
            nb,
            idemb: get("idemb.weight", &[nb, 32])?.to_vec(),
            kemb: get("kemb.weight", &[4, 8])?.to_vec(),
            remb: get("remb.weight", &[NR as usize + 1, 16])?.to_vec(),
            cemb: get("cemb.weight", &[NC as usize + 1, 16])?.to_vec(),
            demb: get("demb.weight", &[5, 8])?.to_vec(),
            clsemb: get("clsemb.weight", &[3, 8])?.to_vec(),
            pclsemb: get("pclsemb.weight", &[3, 8])?.to_vec(),
            semb: get("semb.weight", &[16, 16])?.to_vec(),
            bemb: get("bemb.weight", &[20, 16])?.to_vec(),
            typ: get("typ.weight", &[3, d])?.to_vec(),
            piece_in: (lin("piece_in.0", pin, d)?, lin("piece_in.2", d, d)?),
            tile_in: (lin("tile_in.0", 46, d)?, lin("tile_in.2", d, d)?),
            glob_in: (
                lin("glob_in.0", fg + fe + 16 + 16 + 2, d)?,
                lin("glob_in.2", d, d)?,
            ),
            layers,
            norm: ln("norm", d)?,
            piece_head: (lin("piece_head.0", 2 * d, d)?, lin("piece_head.2", d, 1)?),
            pu: lin("pu", d, dh)?,
            tv: lin("tv", d, dh)?,
            gg: lin("gg", GEO + 2, dh)?,
            dd: get("dd.weight", &[4, dh])?.to_vec(),
            fr: lin("fr", d, dh)?,
            bh: lin("bh", d, dh)?,
            gc: lin("gc", d, dh)?,
            ph_ln: ln("place_head.0", dh)?,
            ph2: lin("place_head.2", dh, dh)?,
            ph4: lin("place_head.4", dh, 1)?,

            teremb: get("teremb.weight", &[16, d])?.to_vec(),
            lpg: Packed::from_oxk(get("lpg.weight", &[dh, 2])?, dh, 2),
            lpp: Packed::from_oxk(get("lpp.weight", &[d, 4])?, d, 4),
            sumemb: get("sumemb.weight", &[SUMMON_ROWS, d])?.to_vec(),
            gate: lin("gate", 2 * d, 1)?,
        };
        let t = &head["tab"];
        if t["version"] != "act3autochess@V3_1_1" || t["T"] != T || t["NR"] != NR || t["NC"] != NC {
            return None;
        }
        let bond = strs(&t["bond"]);
        let mut chess = HashMap::new();
        for (cid, c) in t["chess"].as_object()? {
            let gk: Vec<usize> = serde_json::from_value(c["gk"].clone()).ok()?;
            if gk.iter().any(|&i| i >= 65) || c["pcls"].as_u64()? > 2 {
                return None;
            }
            chess.insert(
                cid.clone(),
                ChessRec {
                    sid: c["sid"].as_u64()? as usize,
                    tier: c["tier"].as_f64(),
                    position: c["position"].as_str().map(|s| s.to_string()),
                    hitfly: c["hitfly"].as_bool()?,
                    bonds: strs(&c["bonds"]),
                    gk,
                    rg: pairs(&c["rg"]),
                    pcls: c["pcls"].as_u64()? as u8,
                },
            );
        }
        let stages = serde_json::from_value(t["stages"].clone()).ok()?;
        let mut tab_chess = HashMap::new();
        for (cid, c) in t["tab_chess"].as_object()? {
            tab_chess.insert(
                cid.clone(),
                TabChess {
                    place: c["place"].as_str()?.into(),
                    tokens: strs(&c["tokens"]),
                    owner: pairs(&c["owner"]),
                },
            );
        }
        let stages_idx = strs(&t["stages_idx"]);
        let terrain = &t["terrain"];
        if terrain["stages"] != t["stages_idx"]
            || terrain["cells"].as_array()?.len() != stages_idx.len()
        {
            return None;
        }
        let mut rows = Vec::new();
        for cells in terrain["cells"].as_array()? {
            let mut row = vec![0u8; G];
            for e in cells.as_array()? {
                let id = e[1].as_u64()?;
                if id >= 16 {
                    return None;
                }
                *row.get_mut(e[0].as_u64()? as usize)? = id as u8;
            }
            rows.push(row);
        }
        if bond.len() != 26 || t["ngk"] != 65 || t["ne"] != fe || stages_idx.len() != 12 {
            return None;
        }
        let tab = Tab {
            bi: bond
                .iter()
                .enumerate()
                .map(|(i, b)| (b.clone(), i))
                .collect(),
            nbond: bond.len(),
            ngk: 65,
            basei: serde_json::from_value(t["basei"].clone()).ok()?,
            eki: serde_json::from_value(t["eki"].clone()).ok()?,
            ne: fe,
            sti: stages_idx
                .into_iter()
                .enumerate()
                .map(|(i, s)| (s, i))
                .collect(),
            bosses: strs(&t["bosses"]),
            chess,
            stages,
            tab_chess,
            tab_tokens: serde_json::from_value(t["tab_tokens"].clone()).ok()?,
            tok_inside: strs(&t["tok_inside"]).into_iter().collect(),
            tok_outside: strs(&t["tok_outside"]).into_iter().collect(),
            adj_token: t["adj_token"].as_str()?.into(),
            log1p: serde_json::from_value(t["log1p"].clone()).ok()?,
            terrain: rows,
            lp: crate::lpfeat::LpTab::from_json(&t["lp"]).ok()?,
            sumrow: strs(&t["sumids"])
                .into_iter()
                .enumerate()
                .filter(|(i, _)| i + 1 < SUMMON_ROWS)
                .map(|(i, k)| (k, i + 1))
                .collect(),
            tok_range: t["tok_range"]
                .as_object()?
                .iter()
                .map(|(k, v)| {
                    (
                        k.clone(),
                        (
                            pairs(&v["g"]),
                            v["v"]
                                .as_object()
                                .map(|o| o.iter().map(|(ok, ov)| (ok.clone(), pairs(ov))).collect())
                                .unwrap_or_default(),
                        ),
                    )
                })
                .collect(),
        };
        if tab.eki.values().any(|&v| v >= fe) {
            return None;
        }
        Some(Model { net, tab })
    }
}
