use super::*;
use arrow::array::Float32Array;

#[test]
fn rejects_junk_without_creating_an_object() -> Result<()> {
    let scratch = tempfile::tempdir()?;
    let path = scratch.path().join("samples.parquet");
    for (data, reason) in [
        (vec![], "no_samples"),
        (b"hello".to_vec(), "no_samples"),
        (vec![0x78, 0x9c, 0xff], "unreadable"),
        (2u32.to_le_bytes().to_vec(), "unreadable"),
    ] {
        assert_eq!(parse(data, &path, false)?, reject(reason));
        assert!(!path.exists());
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
        date: String::new(),
        time: String::new(),
        declared: json!({}),
    };
    let output = tempfile::tempdir()?;
    let path = output.path().join("samples.parquet");
    let reply = write(log, &path, false)?;
    let reader =
        parquet::arrow::arrow_reader::ParquetRecordBatchReaderBuilder::try_new(File::open(path)?)?;
    assert_eq!(reader.metadata().num_row_groups(), 2);
    let table = reader.build()?.next().unwrap()?;
    let facts = table.column_by_name("facts").unwrap().as_string::<i32>();
    assert_eq!(facts.null_count(), 9);
    let header: Value = serde_json::from_str(facts.value(0))?;
    assert_eq!(header["fingerprint"], reply["recordings"][0]["fingerprint"]);
    assert_eq!(header["channels"].as_array().unwrap().len(), 2);
    let meta = &header["channels"][0];
    for field in ["invalid", "not_a_number", "ties", "gaps", "backward"] {
        assert_eq!(meta[field], 1);
    }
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
