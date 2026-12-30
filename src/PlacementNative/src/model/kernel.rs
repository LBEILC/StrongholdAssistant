// 移植自 AlphaArk v0.3.1 engine/src/gen.rs（GPL-3.0-or-later）。
// 2026-12-23 修改，详见 README.md。
//! 矩阵按 16 列分块，沿内维依次融合乘加，最后加偏置。归一化按上游顺序以双精度累加。
pub(super) struct Packed {
    pub(super) k: usize,
    o: usize,
    np: usize,
    data: Vec<f32>,
}
impl Packed {
    pub(super) fn from_kxo(w: &[f32], k: usize, o: usize) -> Packed {
        let np = o / 16;
        let rem = o - np * 16;
        let mut data = Vec::with_capacity(k * o);
        for p in 0..np {
            for kk in 0..k {
                data.extend_from_slice(&w[kk * o + p * 16..kk * o + p * 16 + 16]);
            }
        }
        for kk in 0..k {
            data.extend_from_slice(&w[kk * o + np * 16..kk * o + np * 16 + rem]);
        }
        Packed { k, o, np, data }
    }

    pub(super) fn from_oxk(w: &[f32], o: usize, k: usize) -> Packed {
        let mut t = vec![0f32; k * o];
        for j in 0..o {
            for kk in 0..k {
                t[kk * o + j] = w[j * k + kk];
            }
        }
        Packed::from_kxo(&t, k, o)
    }
}
pub(super) fn gemm(x: &[f32], rows: usize, w: &Packed, bias: Option<&[f32]>, y: &mut [f32]) {
    if is_x86_feature_detected!("avx2") && is_x86_feature_detected!("fma") {
        // 两个指令集均已确认可用。向量化只改变并行列数，乘加顺序与普通路径相同。
        unsafe {
            gemm_avx2(x, rows, w, bias, y);
        }
    } else {
        gemm_inner(x, rows, w, bias, y);
    }
}

#[target_feature(enable = "avx2,fma")]
fn gemm_avx2(x: &[f32], rows: usize, w: &Packed, bias: Option<&[f32]>, y: &mut [f32]) {
    gemm_inner(x, rows, w, bias, y);
}

#[inline(always)]
fn gemm_inner(x: &[f32], rows: usize, w: &Packed, bias: Option<&[f32]>, y: &mut [f32]) {
    let (k, o) = (w.k, w.o);
    for p in 0..w.np {
        let wp = &w.data[p * k * 16..(p + 1) * k * 16];
        // 同时累积四行，复用当前权重块。余下不足四行的部分逐行处理。
        let end = rows / 4 * 4;
        for r in (0..end).step_by(4) {
            let xr = &x[r * k..(r + 4) * k];
            let mut acc = [[0f32; 16]; 4];
            for (kk, wr) in wp.chunks_exact(16).enumerate() {
                for i in 0..4 {
                    let v = xr[i * k + kk];
                    for j in 0..16 {
                        acc[i][j] = v.mul_add(wr[j], acc[i][j]);
                    }
                }
            }
            for (i, row) in acc.iter().enumerate() {
                let start = (r + i) * o + p * 16;
                let yr = &mut y[start..start + 16];
                if let Some(b) = bias {
                    for j in 0..16 {
                        yr[j] = row[j] + b[p * 16 + j];
                    }
                } else {
                    yr.copy_from_slice(row);
                }
            }
        }
        for r in end..rows {
            let xr = &x[r * k..r * k + k];
            let mut acc = [0f32; 16];
            for kk in 0..k {
                let xv = xr[kk];
                let wr = &wp[kk * 16..kk * 16 + 16];
                for j in 0..16 {
                    acc[j] = xv.mul_add(wr[j], acc[j]);
                }
            }
            let yr = &mut y[r * o + p * 16..r * o + p * 16 + 16];
            match bias {
                Some(b) => {
                    for j in 0..16 {
                        yr[j] = acc[j] + b[p * 16 + j];
                    }
                }
                None => yr.copy_from_slice(&acc),
            }
        }
    }
    gemm_rem(x, rows, w, bias, y);
}

#[inline(always)]
fn gemm_rem(x: &[f32], rows: usize, w: &Packed, bias: Option<&[f32]>, y: &mut [f32]) {
    let (k, o, c0) = (w.k, w.o, w.np * 16);
    let rem = o - c0;
    if rem == 0 {
        return;
    }
    let wr = &w.data[c0 * k..];
    for j in 0..rem {
        let mut r = 0;
        while r + 4 <= rows {
            let (mut a0, mut a1, mut a2, mut a3) = (0f32, 0f32, 0f32, 0f32);
            for kk in 0..k {
                let wv = wr[kk * rem + j];
                a0 = x[r * k + kk].mul_add(wv, a0);
                a1 = x[(r + 1) * k + kk].mul_add(wv, a1);
                a2 = x[(r + 2) * k + kk].mul_add(wv, a2);
                a3 = x[(r + 3) * k + kk].mul_add(wv, a3);
            }
            for (q, a) in [a0, a1, a2, a3].into_iter().enumerate() {
                y[(r + q) * o + c0 + j] = match bias {
                    Some(b) => a + b[c0 + j],
                    None => a,
                };
            }
            r += 4;
        }
        while r < rows {
            let mut a = 0f32;
            for kk in 0..k {
                a = x[r * k + kk].mul_add(wr[kk * rem + j], a);
            }
            y[r * o + c0 + j] = match bias {
                Some(b) => a + b[c0 + j],
                None => a,
            };
            r += 1;
        }
    }
}

// 以 ln 2 约化后按霍纳法计算，保留上游系数的精度与运算顺序。
#[allow(clippy::excessive_precision)]
#[inline(always)]
fn expf(x: f32) -> f32 {
    const LOG2E: f64 = std::f64::consts::LOG2_E;
    const LN2_HI: f64 = 6.93147180369123816490e-01;
    const LN2_LO: f64 = 1.90821492927058770002e-10;
    const MAGIC: f64 = 6755399441055744.0;

    let xd = x as f64;
    let xd = if xd < -200.0 { -200.0 } else { xd };
    let xd = if xd > 100.0 { 100.0 } else { xd };
    let t = xd * LOG2E + MAGIC;
    let n = t - MAGIC;
    let ni = (t.to_bits() as i64).wrapping_sub(MAGIC.to_bits() as i64);
    let r = (xd - n * LN2_HI) - n * LN2_LO;
    let p = 1.0 / 3628800.0 + r * (1.0 / 39916800.0);
    let p = 1.0 / 362880.0 + r * p;
    let p = 1.0 / 40320.0 + r * p;
    let p = 1.0 / 5040.0 + r * p;
    let p = 1.0 / 720.0 + r * p;
    let p = 1.0 / 120.0 + r * p;
    let p = 1.0 / 24.0 + r * p;
    let p = 1.0 / 6.0 + r * p;
    let p = 0.5 + r * p;
    let p = 1.0 + r * p;
    let p = 1.0 + r * p;
    (p * f64::from_bits(((ni + 1023) << 52) as u64)) as f32
}

// 与模型的单精度 erf 近似使用同一组系数。
#[allow(clippy::excessive_precision)]
#[inline(always)]
fn gelu(v: f32) -> f32 {
    const P: f32 = 0.3275911;
    const P1: f32 = 0.254829592;
    const P2: f32 = -0.284496736;
    const P3: f32 = 1.421413741;
    const P4: f32 = -1.453152027;
    const P5: f32 = 1.061405429;
    let x = v * std::f32::consts::FRAC_1_SQRT_2;
    let t = 1.0 / P.mul_add(x.abs(), 1.0);
    let r = P5
        .mul_add(t, P4)
        .mul_add(t, P3)
        .mul_add(t, P2)
        .mul_add(t, P1);
    let e = expf(-(x * x));
    let y = (-e * t).mul_add(r, 1.0);
    let erf = f32::from_bits(y.to_bits() ^ (x.to_bits() & 0x8000_0000));
    (v * 0.5) * (1.0 + erf)
}

#[inline(always)]
pub(super) fn layer_norm(x: &[f32], rows: usize, ln: &super::Ln, y: &mut [f32]) {
    let d = ln.g.len();
    for r in 0..rows {
        let xr = &x[r * d..(r + 1) * d];

        let mut s = [0f64; 4];
        for c in xr.chunks_exact(4) {
            for l in 0..4 {
                s[l] += c[l] as f64;
            }
        }
        let mean = (s[0] + s[1] + s[2] + s[3]) / d as f64;
        let mut q = [0f64; 4];
        for c in xr.chunks_exact(4) {
            for l in 0..4 {
                let e = c[l] as f64 - mean;
                q[l] += e * e;
            }
        }
        let var = ((q[0] + q[1] + q[2] + q[3]) / d as f64) as f32;
        let rstd = 1.0f32 / (var + 1e-5f32).sqrt();
        let bias = -rstd * (mean as f32);
        let yr = &mut y[r * d..(r + 1) * d];
        for j in 0..d {
            yr[j] = (xr[j] * rstd + bias) * ln.g[j] + ln.b[j];
        }
    }
}

#[inline(always)]
pub(super) fn softmax_row(s: &mut [f32]) {
    let mut m = s[0];
    for &v in s.iter() {
        if v > m {
            m = v;
        }
    }
    exps(s, m);
    let mut sum = 0f64;
    for v in s.iter() {
        sum += *v as f64;
    }
    let inv = 1.0 / sum;
    for v in s.iter_mut() {
        *v = (*v as f64 * inv) as f32;
    }
}

#[inline(always)]
pub(super) fn log_norm(xs: &[f32]) -> (f32, f32) {
    let mut m = f32::NEG_INFINITY;
    for &v in xs {
        if v > m {
            m = v;
        }
    }
    let mut e = xs.to_vec();
    exps(&mut e, m);
    let mut s = 0f64;
    for v in &e {
        s += *v as f64;
    }
    (m, ((s as f32) as f64).ln() as f32)
}

pub(super) fn activate(x: &mut [f32]) {
    if is_x86_feature_detected!("avx2") && is_x86_feature_detected!("fma") {
        // 与矩阵乘法共用指令集条件，避免逐元素调用软件乘加。
        unsafe {
            activate_avx2(x);
        }
    } else {
        activate_inner(x);
    }
}

#[target_feature(enable = "avx2,fma")]
fn activate_avx2(x: &mut [f32]) {
    activate_inner(x);
}

#[inline(always)]
fn activate_inner(x: &mut [f32]) {
    for v in x {
        *v = gelu(*v);
    }
}
#[inline(always)]
fn exps(x: &mut [f32], m: f32) {
    for v in x {
        *v = expf(*v - m);
    }
}
