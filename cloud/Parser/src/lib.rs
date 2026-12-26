//! Decode one original. Keep each channel in its own row group so a reader can
//! skip unrelated clocks. Put the catalogue and logger laps on the first sample.
use anyhow::{Result, ensure};
use arrow::{
    array::{
        Array, ArrayRef, AsArray, Int64Array, RecordBatch, StringArray, UInt32Array, new_null_array,
    },
    compute::{cast, take},
    datatypes::{DataType, Field, Float64Type, Int32Type, Int64Type, Schema},
    ipc::writer::StreamWriter,
};
use flate2::read::ZlibDecoder;
use parquet::{arrow::ArrowWriter, basic::Compression, file::properties::WriterProperties};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    fs::File,
    io::{Read, Write},
    path::Path,
    process::{Command, Stdio},
    sync::Arc,
};

const MAX_BYTES: u64 = 512 << 20;

struct Log {
    decoder: &'static str,
    channels: BTreeMap<String, RecordBatch>,
    laps: RecordBatch,
    serial: Option<String>,
    date: String,
    time: String,
    declared: Value,
}

fn decode(data: Vec<u8>) -> Result<Log> {
    if data.starts_with(&2u32.to_le_bytes()) {
        let file = libibt::read_ibt(data)?;
        let ticks = file.build_timecodes()?;
        let mut channels = BTreeMap::new();
        for header in &file.var_headers {
            let name = &header.name;
            let batch = file.channel_to_arrow(name, &ticks)?;
            // iRacing exposes per-car arrays on a shared clock. Keep every index.
            if let Some(list) = batch.column(1).as_fixed_size_list_opt() {
                let n = list.value_length() as u32;
                for index in 0..n {
                    let indices = UInt32Array::from_iter_values(
                        (0..list.len() as u32).map(|row| row * n + index),
                    );
                    let values = take(list.values(), &indices, None)?;
                    let field = batch
                        .schema()
                        .field(1)
                        .clone()
                        .with_data_type(values.data_type().clone());
                    let schema = Schema::new(vec![batch.schema().field(0).clone(), field]);
                    channels.insert(
                        format!("{name}[{index}]"),
                        RecordBatch::try_new(Arc::new(schema), vec![ticks.clone(), values])?,
                    );
                }
            } else {
                channels.insert(name.clone(), batch);
            }
        }
        return Ok(Log {
            decoder: "libibt 0.2.0",
            channels,
            laps: file.extract_laps(&ticks)?,
            serial: None,
            date: String::new(),
            time: String::new(),
            declared: json!({"driver":"","vehicle":"","venue":"","series":"","session":"","comment":""}),
        });
    }

    let mut log = libxrk::parser::parse_xrk(&data, None)?;
    let gps = libxrk::process_gps(&log)?;
    let m = libxrk::metadata::extract_metadata(&log);
    let mut channels = libxrk::arrow::build_all_channel_batches(
        std::mem::take(&mut log.channel_data),
        &log.channels,
        &libxrk::gps_reserved_names(&log),
        libxrk::arrow::format_float,
    )?;
    if let Some(fixes) = gps.channels {
        channels.extend(libxrk::arrow::build_gps_channel_batches(fixes)?);
    }
    Ok(Log {
        decoder: "libxrk 0.14.1",
        channels: channels.into_iter().collect(),
        laps: libxrk::arrow::build_laps_batch(&gps.laps)?,
        serial: m.logger_id.map(|id| id.to_string()),
        date: m.log_date.unwrap_or_default(),
        time: m.log_time.unwrap_or_default(),
        declared: json!({"driver": m.driver.unwrap_or_default(), "vehicle": m.vehicle.unwrap_or_default(), "venue": m.venue.unwrap_or_default(),
            "series": m.series.unwrap_or_default(), "session": m.session.unwrap_or_default(), "comment": m.long_comment.unwrap_or_default()}),
    })
}

fn clock(log: &Log) -> Result<Value> {
    let mut clock = json!({"source":"logger_local", "t0_utc_ms":null,
        "Log Date":log.date, "Log Time":log.time});
    let (Some(week), Some(itow), Some(fix)) = (
        log.channels.get("GPS_Week"),
        log.channels.get("GPS_ITOW"),
        log.channels.get("GPS_Fix"),
    ) else {
        return Ok(clock);
    };
    let week = cast(week.column(1), &DataType::Float64)?;
    let fix = cast(fix.column(1), &DataType::Float64)?;
    let mut times = Vec::new();
    for (((w, f), t), tick) in week
        .as_primitive::<Float64Type>()
        .iter()
        .zip(fix.as_primitive::<Float64Type>())
        .zip(itow.column(1).as_primitive::<Float64Type>())
        .zip(itow.column(0).as_primitive::<Int64Type>())
    {
        if let (Some(w), Some(f), Some(t), Some(tick)) = (w, f, t, tick)
            && f >= 2.
            && w > 0.
            && t.is_finite()
        {
            times.push(315_964_800_000. + w * 604_800_000. + t - 18_000. - tick as f64);
        }
    }
    if !times.is_empty() {
        times.sort_unstable_by(f64::total_cmp);
        let median = |v: &[f64]| (v[(v.len() - 1) / 2] + v[v.len() / 2]) / 2.;
        let center = median(&times);
        let n = times.len();
        times.retain(|t| (t - center).abs() < 2000.);
        if times.len() * 2 > n {
            clock["source"] = json!("gps");
            clock["t0_utc_ms"] = json!(median(&times).round_ties_even() as i64);
            clock["spread_ms"] =
                json!((times[times.len() - 1] - times[0]).round_ties_even() as i64);
            clock["fixes"] = json!(times.len());
            clock["fixes_rejected"] = json!(n - times.len());
        }
    }
    Ok(clock)
}

// Only readings participate in deduplication. An XRK, its XRZ and a copy with a
// different driver label describe the same recording. Canonicalize NaN payloads.
fn fingerprint(
    hash: &mut Sha256,
    name: &str,
    kind: &str,
    tick: &ArrayRef,
    f: &ArrayRef,
    i: &ArrayRef,
) {
    hash.update(format!("[{}, \"{kind}\"]", json!(name)));
    for column in [tick, f, i] {
        hash.update(
            (0..column.len())
                .map(|j| column.is_valid(j) as u8)
                .collect::<Vec<_>>(),
        );
        if column.data_type() == &DataType::Float64 {
            for value in column.as_primitive::<Float64Type>() {
                let v = value.unwrap_or(0.);
                hash.update(if v.is_nan() { f64::NAN } else { v }.to_le_bytes());
            }
        } else {
            for value in column.as_primitive::<Int64Type>() {
                hash.update(value.unwrap_or(0).to_le_bytes());
            }
        }
    }
}

fn describe(name: &str, batch: &RecordBatch, hash: &mut Sha256) -> Result<Value> {
    use DataType::*;
    let field = batch.schema().field(1).clone();
    let mut meta = field.metadata().clone();
    let kind = match field.data_type() {
        Boolean => "bool".into(),
        Float16 => "halffloat".into(),
        Float32 => "float".into(),
        Float64 => "double".into(),
        t => t.to_string().to_lowercase(),
    };
    let (f, i) = columns(batch)?;
    fingerprint(hash, name, &kind, batch.column(0), &f, &i);
    let ticks = batch.column(0).as_primitive::<Int64Type>().values();
    let (mut backward, mut ties, mut gaps, mut live, mut span) = (0, 0, 0, 0i64, 0i64);
    for pair in ticks.windows(2) {
        match pair[1].saturating_sub(pair[0]) {
            ..0 => backward += 1,
            0 => ties += 1,
            ms @ 1..1000 => {
                live += 1;
                span += ms;
            }
            _ => gaps += 1,
        }
    }
    Ok(json!({
        "name":name, "type":kind, "units":meta.remove("units").unwrap_or_default(),
        "interpolate":meta.remove("interpolate").map(|x| x=="True"),
        "count":ticks.len(), "invalid":batch.column(1).null_count(),
        "not_a_number":f.as_primitive::<Float64Type>().iter().flatten().filter(|v|v.is_nan()).count(),
        "first_ms":ticks.iter().min(), "last_ms":ticks.iter().max(),
        "rate_hz":(span>0).then_some(1000. * live as f64 / span as f64),
        "gaps":gaps, "ties":ties, "backward":backward, "logged":serde_json::to_string(&meta)?,
    }))
}

fn columns(batch: &RecordBatch) -> Result<(ArrayRef, ArrayRef)> {
    let values = batch.column(1);
    Ok(if values.data_type().is_floating() {
        (
            cast(values, &DataType::Float64)?,
            new_null_array(&DataType::Int64, values.len()),
        )
    } else {
        (
            new_null_array(&DataType::Float64, values.len()),
            cast(values, &DataType::Int64)?,
        )
    })
}

fn samples(
    name: &str,
    batch: &RecordBatch,
    schema: &Arc<Schema>,
    header: &mut Option<String>,
) -> Result<RecordBatch> {
    let n = batch.num_rows();
    let (f, i) = columns(batch)?;
    let mut arrays: Vec<ArrayRef> = vec![
        Arc::new(StringArray::from_iter_values(std::iter::repeat_n(name, n))),
        Arc::new(Int64Array::from_iter_values(0..n as i64)),
        batch.column(0).clone(),
        f,
        i,
    ];
    if schema.fields().len() == 6 {
        arrays.push(Arc::new(StringArray::from_iter(
            (0..n).map(|_| header.take()),
        )));
    }
    Ok(RecordBatch::try_new(schema.clone(), arrays)?)
}

// The science kernels see the decoded arrays through a local pipe. The
// isolated decoder has neither the read URL nor the write URL.
fn analyse(log: &Log, facts: &mut Value, schema: &Arc<Schema>) -> Result<Value> {
    let mut process = Command::new("python")
        .args(["-I", "-m", "motorsports_data_notebook.cloud_etl.structure"])
        .env_clear()
        // M0 looks for a user profile. The image's numeric UID has no passwd entry.
        .env("HOME", "/")
        .env("PATH", std::env::var_os("PATH").unwrap_or_default())
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .spawn()?;
    {
        let mut pipe = process.stdin.take().unwrap();
        writeln!(pipe, "{facts}")?;
        let selected = Arc::new(schema.project(&[0, 1, 2, 3, 4])?);
        let mut stream = StreamWriter::try_new(pipe, &selected)?;
        for (name, batch) in &log.channels {
            if batch.num_rows() == 0 {
                continue;
            }
            stream.write(&samples(name, batch, &selected, &mut None)?)?;
        }
        stream.finish()?;
    }
    let response = process.wait_with_output()?;
    ensure!(response.status.success(), "motion analysis failed");
    let mut derived: Value = serde_json::from_slice(&response.stdout)?;
    for key in [
        "layout_id",
        "intervals",
        "verdict",
        "outside_windows",
        "bindings",
    ] {
        facts[key] = derived[key].take();
    }
    Ok(derived["periods"].take())
}

fn write(log: Log, output: &Path, science: bool) -> Result<Value> {
    use DataType::*;
    let mut hash = Sha256::new();
    let mut channels = Vec::new();
    let mut catalogue = Vec::new();
    let mut duration = i64::MIN;
    let mut count = 0;
    for (name, batch) in &log.channels {
        let info = describe(name, batch, &mut hash)?;
        catalogue.push(json!({"name":name, "units":info["units"]}));
        count += batch.num_rows();
        if let Some(end) = info["last_ms"].as_i64() {
            duration = duration.max(end);
        }
        channels.push(info);
    }
    if count == 0 {
        return Ok(reject("no_samples"));
    }
    let intervals = &log.laps;
    let laps: Vec<_> = (0..intervals.num_rows())
        .map(|j| {
            json!({
                "num":intervals.column(0).as_primitive::<Int32Type>().value(j),
                "start_ms":intervals.column(1).as_primitive::<Int64Type>().value(j),
                "end_ms":intervals.column(2).as_primitive::<Int64Type>().value(j),
                "kind":intervals.column(3).as_string::<i32>().value(j),
            })
        })
        .collect();
    let clock = clock(&log)?;
    let id = format!("{:x}", hash.finalize());
    let mut facts = json!({
        "fingerprint":id, "decoder":log.decoder, "device_serial":log.serial, "t0_utc":clock["t0_utc_ms"],
        "clock_source":clock["source"], "clock":clock.to_string(), "duration_ms":duration, "count":count,
        "channels":channels, "laps":laps,
    });
    let schema = Arc::new(Schema::new(vec![
        Field::new("channel", Utf8, false),
        Field::new("ord", Int64, false),
        Field::new("tick_ms", Int64, false),
        Field::new("f", Float64, true),
        Field::new("i", Int64, true),
        Field::new("facts", Utf8, true),
    ]));
    let periods = if science && log.decoder.starts_with("libxrk") {
        analyse(&log, &mut facts, &schema)?
    } else {
        Value::Null
    };
    let props = WriterProperties::builder()
        .set_compression(Compression::ZSTD(Default::default()))
        .set_dictionary_enabled(false)
        .set_column_dictionary_enabled("channel".into(), true)
        .set_max_row_group_size(count)
        .build();
    let mut writer = ArrowWriter::try_new(File::create(output)?, schema.clone(), Some(props))?;
    let mut header = Some(facts.to_string());
    for (name, batch) in log.channels {
        let n = batch.num_rows();
        if n == 0 {
            continue;
        }
        writer.write(&samples(&name, &batch, &schema, &mut header)?)?;
        writer.flush()?;
    }
    writer.close()?;
    Ok(
        json!({"status":"parsed","format":if log.decoder.starts_with("libibt"){"ibt"}else{"aim"},
        "decoder":log.decoder, "recordings":[{"ord":0,"fingerprint":id,"device_serial":log.serial,
        "duration_ms":duration,"count":count,"clock":clock,"declared":log.declared,
        "channel_catalogue":catalogue,"periods":periods.as_array().cloned().unwrap_or_default()}]}),
    )
}

fn reject(reason: &str) -> Value {
    json!({"status":"rejected", "reason":reason,"recordings":[]})
}

pub fn parse(data: Vec<u8>, output: &Path, science: bool) -> Result<Value> {
    let data = if data.first() == Some(&0x78) {
        let mut raw = Vec::new();
        if ZlibDecoder::new(&data[..])
            .take(MAX_BYTES + 1)
            .read_to_end(&mut raw)
            .is_err()
        {
            return Ok(reject("unreadable"));
        }
        raw
    } else {
        data
    };
    if data.len() > MAX_BYTES as usize {
        return Ok(reject("too_large"));
    }
    match decode(data) {
        Ok(log) => write(log, output, science),
        Err(_) => Ok(reject("unreadable")),
    }
}

#[cfg(test)]
mod tests;
