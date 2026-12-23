use super::*;
use serde_json::json;
use std::ptr::{null, null_mut};

fn init(path: &[u8]) -> i32 {
    unsafe { sa_placement_init(path.as_ptr(), path.len() as i32) }
}

fn run(req: &[u8], out: &mut [u8]) -> i32 {
    unsafe {
        sa_placement_run(
            req.as_ptr(),
            req.len() as i32,
            out.as_mut_ptr(),
            out.len() as i32,
        )
    }
}

#[test]
fn invalid_arguments_leave_output_untouched() {
    let mut out = [0xa5; 512];
    assert_eq!(sa_placement_version(), 1);
    unsafe {
        assert!(sa_placement_init(null(), 1) < 0);
        assert!(sa_placement_init(b"x".as_ptr(), -1) < 0);
        assert!(sa_placement_run(null(), 1, out.as_mut_ptr(), 1) < 0);
        assert!(sa_placement_run(b"{}".as_ptr(), 2, null_mut(), 1) < 0);
        assert!(sa_placement_run(b"{}".as_ptr(), 2, out.as_mut_ptr(), -1) < 0);
        assert!(sa_placement_run(b"{}".as_ptr(), -1, out.as_mut_ptr(), 1) < 0);
    }
    assert!(init(b"") < 0);
    assert!(init(b"\xff") < 0);
    assert!(init(b"Cargo.toml") < 0);
    for req in [b"".as_slice(), b"\xff", b"{", b"{}", b"[]"] {
        assert!(run(req, &mut out) < 0);
    }
    assert_eq!(out, [0xa5; 512]);
}

// 手写棋盘与固定权重的实测结果。坐标按行、列排列，响应不带终止符或计时字段。
fn board() -> Value {
    json!({"mode":"b","state":{
        "stage":"act3autochess_m01","round":3,"boss":false,"hidden":false,
        "lp":30,"lvl":2,"cap":3,"actLayers":0,"bonds":{},
        "pieces":[
            {"uid":1,"id":"chess_char_1_02_a","at":"10,4","d":"RIGHT","e":0,"t":1,"it":[]},
            {"uid":2,"id":"chess_char_1_07_a","at":"11,5","d":"UP","e":0,"t":1,"it":[]}
        ],
        "deployMap":[["10,4","melee"],["10,5","melee"],["11,4","melee"],
                     ["11,5","melee"],["12,4","melee"],["12,5","melee"]],
        "wave":{"routes":[{"s":[9,10],"e":[9,2]}],"enemies":{"enemy_10001_trslim":4}}
    }})
}

#[test]
#[ignore = "需要通过 SA_TEST_WEIGHTS 指定已核对的 placement-v0.2.0.genrs"]
fn fixed_model_contract() {
    let path = std::env::var("SA_TEST_WEIGHTS").unwrap();
    let req = serde_json::to_vec(&board()).unwrap();
    let expected=br#"{"changed":true,"fallback":null,"gain":null,"illegal":0,"mode":"b","plan":[[1,"10,4","DOWN"],[2,"11,5","DOWN"]],"plans":null,"src":"greedy","vPick":null,"vStart":null}"#;
    let mut out = [0xa5; 512];
    assert!(run(&req, &mut out) < 0);
    assert_eq!(init(path.as_bytes()), 0);
    assert!(run(&req, &mut out[..expected.len() - 1]) < 0);
    assert!(run(&req, &mut []) < 0);
    for (pointer, value) in [
        ("/mode", json!("a")),
        ("/state/deployMap/0/0", json!("19,0")),
        ("/state/deployMap/1/0", json!("10,4")),
        ("/state/wave/routes/0/s/0", json!(1e100)),
        ("/state/pieces/0/at", json!("0,-1")),
    ] {
        let mut bad = board();
        *bad.pointer_mut(pointer).unwrap() = value;
        assert!(run(&serde_json::to_vec(&bad).unwrap(), &mut out) < 0);
    }
    let mut bad = board();
    bad["state"]["summons"] = json!([{"uid":3,"own":1,"n":1e100}]);
    assert!(run(&serde_json::to_vec(&bad).unwrap(), &mut out) < 0);
    assert_eq!(out, [0xa5; 512]);

    // 重新初始化失败不覆盖可用模型。读者和另一轮初始化可以并发。
    assert!(init(b"Cargo.toml") < 0);
    let check = || {
        let mut buf = [0xa5; 512];
        assert_eq!(
            run(&req, &mut buf[1..=expected.len()]),
            expected.len() as i32
        );
        assert_eq!(&buf[1..=expected.len()], expected);
        assert_eq!(buf[0], 0xa5);
        assert!(buf[expected.len() + 1..].iter().all(|&b| b == 0xa5));
    };
    check();
    std::thread::scope(|group| {
        for _ in 0..4 {
            group.spawn(check);
        }
        assert_eq!(init(path.as_bytes()), 0);
    });
    check();

    let empty = br#"{"state":{"pieces":[],"deployMap":[]}}"#;
    let n = run(empty, &mut out);
    assert!(n > 0);
    let fallback: Value = serde_json::from_slice(&out[..n as usize]).unwrap();
    assert_eq!(fallback["src"], "start");
    assert_eq!(fallback["fallback"], "feats: no operator on the board");
}
