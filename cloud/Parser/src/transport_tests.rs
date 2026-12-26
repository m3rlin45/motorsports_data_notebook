use super::*;
use std::thread;

fn store() -> (Server, String) {
    let server = Server::http("127.0.0.1:0").unwrap();
    let base = format!("http://{}/", server.server_addr());
    (server, base)
}

fn next(server: &Server) -> Request {
    server
        .recv_timeout(Duration::from_secs(5))
        .unwrap()
        .expect("missing storage request")
}

fn job(base: &str) -> String {
    json!({"url":format!("{base}raw?read"),"put":format!("{base}recording_id%3D1/samples.parquet?write")}).to_string()
}

#[test]
fn direct_create_must_succeed_before_returning_metadata() {
    for status in [200, 412] {
        let (server, base) = store();
        let service = thread::spawn(move || {
            let get = next(&server);
            assert_eq!(get.method(), &Method::Get);
            assert_eq!(get.url(), "/raw?read");
            get.respond(Response::from_string("log")).unwrap();
            let mut put = next(&server);
            assert_eq!(put.method(), &Method::Put);
            assert_eq!(put.url(), "/recording_id%3D1/samples.parquet?write");
            assert!(put.headers().iter().any(
                |h| h.field.equiv("x-goog-if-generation-match") && h.value.as_str() == "0"
            ));
            assert_eq!(put.body_length(), Some(4));
            let mut bytes = Vec::new();
            put.as_reader().read_to_end(&mut bytes).unwrap();
            assert_eq!(bytes, b"PAR1");
            put.respond(Response::empty(status)).unwrap();
        });
        let reply = import(job(&base).as_bytes(), &base, |mut source, path| {
            let mut bytes = Vec::new();
            source.read_to_end(&mut bytes)?;
            assert_eq!(bytes, b"log");
            std::fs::write(path, b"PAR1")?;
            Ok(json!({"status":"parsed"}))
        });
        service.join().unwrap();
        if status == 200 {
            assert_eq!(reply.unwrap(), r#"{"status":"parsed"}"#);
        } else {
            assert!(reply.is_err());
        }
    }
}

#[test]
fn only_the_two_storage_objects_are_contacted() {
    for link in [
        "http://metadata.google.internal/",
        "https://storage.googleapis.com.other/",
    ] {
        let body = json!({"url":STORAGE,"put":link}).to_string();
        assert!(import(body.as_bytes(), STORAGE, |_, _| unreachable!()).is_err());
    }
    let (server, base) = store();
    let service = thread::spawn(move || {
        let moved =
            Response::empty(302).with_header(Header::from_bytes("Location", "/else").unwrap());
        next(&server).respond(moved).unwrap();
        let second = next(&server);
        assert_eq!(second.url(), "/raw?read");
        second.respond(Response::from_string("junk")).unwrap();
        assert!(
            server
                .recv_timeout(Duration::from_millis(250))
                .unwrap()
                .is_none()
        );
    });
    assert!(import(job(&base).as_bytes(), &base, |_, _| unreachable!()).is_err());
    let rejected = json!({"status":"rejected", "reason":"unreadable"});
    assert_eq!(
        import(job(&base).as_bytes(), &base, |_, _| Ok(rejected.clone())).unwrap(),
        rejected.to_string()
    );
    service.join().unwrap();
}
