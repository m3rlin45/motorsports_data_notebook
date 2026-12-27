use super::*;
use arrow::array::Float32Array;

#[test]
fn rejects_junk_without_creating_an_object() -> Result<()> {
    let scratch = tempfile::tempdir()?;
    let path = scratch.path().join("samples.parquet");
    let laps = scratch.path().join("laps.parquet");
    for (data, reason) in [
        (vec![], "no_samples"),
        (b"hello".to_vec(), "no_samples"),
        (vec![0x78, 0x9c, 0xff], "unreadable"),
        (2u32.to_le_bytes().to_vec(), "unreadable"),
    ] {
        assert_eq!(parse(data, &path, &laps)?, reject(reason));
        assert!(!path.exists() && !laps.exists());
    }
    Ok(())
}

#[test]
fn repeated_and_reversed_ticks_survive_with_missing_readings() -> Result<()> {
    let ticks = Arc::new(Int64Array::from(vec![0, 5, 5, 3, 2000]));
    let readings = Arc::new(Float32Array::from(vec![
        Some(-0.),
        Some(1.),
        None,
        Some(f32::NAN),
        Some(2.),
    ]));
    let channel = RecordBatch::try_from_iter([
        ("timecodes", ticks as ArrayRef),
        ("speed", readings as ArrayRef),
    ])?;
    let log = Log {
        decoder: "libxrk",
        channels: BTreeMap::from([("speed".into(), channel.clone()), ("rpm".into(), channel)]),
        laps: libxrk::arrow::build_laps_batch(&[])?,
        serial: None,
        date: "01/01/2025".into(),
        time: "01:02:03".into(),
        declared: json!({"driver":"recorded"}),
    };
    let output = tempfile::tempdir()?;
    let path = output.path().join("samples.parquet");
    let laps = output.path().join("laps.parquet");
    let reply = write(log, &path, &laps)?;
    let index =
        parquet::arrow::arrow_reader::ParquetRecordBatchReaderBuilder::try_new(File::open(laps)?)?;
    assert_eq!(index.metadata().file_metadata().num_rows(), 0);
    assert!(index.schema().fields().iter().all(|f| !f.is_nullable()));
    let tags = index
        .metadata()
        .file_metadata()
        .key_value_metadata()
        .unwrap();
    assert!(tags.contains(&KeyValue::new("inferno.version".into(), "1".to_string())));
    assert!(
        tags.contains(&KeyValue::new(
            "inferno.fingerprint".into(),
            reply["recordings"][0]["fingerprint"]
                .as_str()
                .unwrap()
                .to_string()
        ))
    );
    let reader =
        parquet::arrow::arrow_reader::ParquetRecordBatchReaderBuilder::try_new(File::open(path)?)?;
    assert_eq!(reader.metadata().num_row_groups(), 2);
    let table = reader.build()?.next().unwrap()?;
    let facts = table.column_by_name("facts").unwrap().as_string::<i32>();
    assert_eq!(facts.null_count(), 9);
    let header: Value = serde_json::from_str(facts.value(0))?;
    assert!(header.get("laps").is_none());
    assert_eq!(header["fingerprint"], reply["recordings"][0]["fingerprint"]);
    assert_eq!(header["channels"].as_array().unwrap().len(), 2);
    let clock: Value = serde_json::from_str(header["clock"].as_str().unwrap())?;
    assert_eq!(
        clock,
        json!({"source":"logger_local", "t0_utc_ms":null, "Log Date":"01/01/2025","Log Time":"01:02:03"})
    );
    assert_eq!(header["declared"]["driver"], "recorded");
    assert_eq!(header["duration_ms"], 2000);
    let meta = &header["channels"][0];
    assert_eq!(meta["count"], 5);
    assert_eq!(meta["type"], "float");
    assert_eq!(
        table
            .column_by_name("tick_ms")
            .unwrap()
            .as_primitive::<Int64Type>()
            .values(),
        &[0, 5, 5, 3, 2000, 0, 5, 5, 3, 2000]
    );
    let channel = table.column_by_name("channel").unwrap().as_string::<i32>();
    assert_eq!(channel.value(0), "rpm");
    assert_eq!(channel.value(5), "speed");
    let ord = table
        .column_by_name("ord")
        .unwrap()
        .as_primitive::<Int64Type>();
    assert_eq!(ord.values(), &[0, 1, 2, 3, 4, 0, 1, 2, 3, 4]);
    let speed = table
        .column_by_name("f")
        .unwrap()
        .as_primitive::<Float64Type>();
    assert!(speed.value(0).is_sign_negative());
    assert!(speed.is_null(2));
    assert!(speed.value(3).is_nan());
    assert_eq!(table.column_by_name("i").unwrap().null_count(), 10);
    Ok(())
}

#[test]
fn number_resets_keep_session_and_logger_order() -> Result<()> {
    use libibt::channel::{LapRecord, build_laps_batch};
    let native = build_laps_batch(&[0, 1].map(|session| LapRecord {
        num: 0,
        start_time: 94000 * i64::from(session),
        end_time: 94000 * (i64::from(session) + 1),
        lap_type: "partial".into(),
        session,
    }))?;
    let scratch = tempfile::tempdir()?;
    let path = scratch.path().join("laps.parquet");
    write_laps(&native, &path, "test")?;
    let reader =
        parquet::arrow::arrow_reader::ParquetRecordBatchReaderBuilder::try_new(File::open(path)?)?;
    let batch = reader.build()?.next().unwrap()?;
    assert_eq!(
        batch
            .schema()
            .fields()
            .iter()
            .map(|field| field.name().as_str())
            .collect::<Vec<_>>(),
        ["ord", "session", "num", "kind", "start_ms", "end_ms"]
    );
    assert_eq!(
        batch
            .column(0)
            .as_primitive::<arrow::datatypes::Int32Type>()
            .values(),
        &[0, 1]
    );
    for (written, logged) in [4, 0, 3, 1, 2].into_iter().enumerate() {
        assert_eq!(batch.column(written + 1), native.column(logged));
    }
    Ok(())
}
