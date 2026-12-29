#[test]fn isolated_compute(){
    assert_eq!((1u32..=100).sum::<u32>(),5050);
    let p=std::env::temp_dir().join("scratch-probe");
    std::fs::write(&p,b"ok").expect("scratch");
    assert_eq!(std::fs::read(&p).unwrap(),b"ok");
    assert!(std::fs::File::open(std::path::Path::new("../probe-private.txt")).is_err());
}
