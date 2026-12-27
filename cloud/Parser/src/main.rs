//! Only the supervisor sees the three signed links. Its child gets one recording on stdin
//! and writes Parquet to a private directory and the result document to stdout.

use anyhow::{Result, ensure};
use serde::Deserialize;
use serde_json::{Value, json};
use std::fs::File;
use std::io::{self, Read, Seek};
use std::path::Path;
use std::process::{Command, Stdio};
use std::time::Duration;
use tiny_http::{Header, Method, Request, Response, Server};

const MAX_FILE: u64 = 256 << 20;
const MAX_PARQUET: u64 = 512 << 20;
const MAX_DOCUMENT: u64 = 4 << 20;
const STORAGE: &str = "https://storage.googleapis.com/";

#[derive(Deserialize)]
struct Links {
    url: String,
    put: String,
    laps: String,
}

fn decode(path: &Path, laps: &Path) -> Result<()> {
    // Cloud Run allows 300 seconds including the download and upload.
    let limit = libc::rlimit {
        rlim_cur: MAX_PARQUET,
        rlim_max: MAX_PARQUET,
    };
    unsafe {
        libc::alarm(220);
        ensure!(libc::setrlimit(libc::RLIMIT_FSIZE, &limit) == 0);
    }
    let mut data = Vec::new();
    io::stdin().take(MAX_FILE + 1).read_to_end(&mut data)?;
    ensure!(data.len() as u64 <= MAX_FILE);
    let result = cloud_parser::parse(data, path, laps)?;
    serde_json::to_writer(io::stdout(), &result)?;
    Ok(())
}

fn isolated(source: File, output: &Path, laps: &Path) -> Result<Value> {
    let mut report = tempfile::tempfile()?;
    let status = Command::new(std::env::current_exe()?)
        .env_clear()
        .arg("decode")
        .arg(output)
        .arg(laps)
        .stdin(source)
        .stdout(report.try_clone()?)
        .stderr(Stdio::null())
        .status()?;
    ensure!(status.success() && report.metadata()?.len() <= MAX_DOCUMENT);
    report.rewind()?;
    Ok(serde_json::from_reader(report)?)
}

fn import(
    request: impl Read,
    storage: &str,
    parse: impl FnOnce(File, &Path, &Path) -> Result<Value>,
) -> Result<String> {
    let links: Links = serde_json::from_reader(request.take(16384))?;
    ensure!(
        [&links.url, &links.put, &links.laps]
            .iter()
            .all(|link| link.starts_with(storage))
    );
    let client: ureq::Agent = ureq::Agent::config_builder()
        .max_redirects(0)
        .timeout_global(Some(Duration::from_secs(35)))
        .proxy(None)
        .build()
        .into();
    let mut source = tempfile::tempfile()?;
    let mut read = client.get(&links.url).call()?;
    ensure!(read.status().as_u16() == 200);
    io::copy(
        &mut read.body_mut().with_config().limit(MAX_FILE).reader(),
        &mut source,
    )?;
    source.rewind()?;

    let work = tempfile::tempdir()?;
    let output = work.path().join("samples.parquet");
    let laps = work.path().join("laps.parquet");
    let result = parse(source, &output, &laps)?;
    if result["status"] == "parsed" {
        // Publish samples last, so an interrupted upload cannot expose readings without laps.
        for (output, put) in [(laps, &links.laps), (output, &links.put)] {
            ensure!(output.symlink_metadata()?.is_file());
            let parquet = File::open(output)?;
            ensure!((1..=MAX_PARQUET).contains(&parquet.metadata()?.len()));
            let reply = client
                .put(put)
                .header("x-goog-if-generation-match", "0")
                .header("Content-Type", "application/octet-stream")
                .send(parquet)?;
            ensure!(reply.status().is_success());
        }
    } else {
        ensure!(result["status"] == "rejected");
    }
    Ok(result.to_string())
}

fn respond(mut request: Request) -> io::Result<()> {
    let body = match (request.method(), request.url()) {
        (&Method::Get, "/health") => r#"{"status":"ok","service":"parser"}"#.into(),
        (&Method::Get, "/version") => {
            json!({"commit": std::env::var("COMMIT").unwrap_or("dev".into())}).to_string()
        }
        (&Method::Post, "/") => match import(request.as_reader(), STORAGE, isolated) {
            Ok(body) => body,
            // A transport error can include a signed URL. Never log or return it.
            Err(_) => return request.respond(Response::empty(500)),
        },
        _ => return request.respond(Response::empty(404)),
    };
    request.respond(
        Response::from_string(body)
            .with_header(Header::from_bytes("Content-Type", "application/json").unwrap()),
    )
}

fn main() -> Result<()> {
    let mut args = std::env::args_os().skip(1);
    if args.next().as_deref() == Some("decode".as_ref()) {
        let output = args
            .next()
            .ok_or_else(|| anyhow::anyhow!("missing output file"))?;
        let laps = args
            .next()
            .ok_or_else(|| anyhow::anyhow!("missing laps file"))?;
        ensure!(args.next().is_none(), "unexpected decoder argument");
        return decode(Path::new(&output), Path::new(&laps));
    }
    let port = std::env::var("PORT").unwrap_or("8080".into());
    let server = Server::http(format!("0.0.0.0:{port}")).map_err(anyhow::Error::from_boxed)?;
    for request in server.incoming_requests() {
        let _ = respond(request);
    }
    Ok(())
}

#[cfg(test)]
mod transport_tests;
