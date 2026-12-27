namespace InfernoCloud.Service;

/// <summary>Each BigQuery wildcard covers one schema. Both files use the recording's team and ID.</summary>
public static class RecordingFiles
{
    public static string Folder(Guid team) => $"t/{team:D}/parsed";

    public static string Samples(Guid team, Guid recording) => $"{Folder(team)}/logger/recording_id={recording:D}/samples.parquet";

    public static string Laps(Guid team, Guid recording) => $"{Folder(team)}/laps/recording_id={recording:D}/laps.parquet";
}
