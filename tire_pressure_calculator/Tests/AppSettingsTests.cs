using System.Text.Json;

namespace TirePressureCalculator.Tests;

public class AppSettingsTests
{
    private sealed class InMemoryStorage(string? contents) : ISettingsStorage
    {
        public string? Contents = contents;
        public string? Read() => Contents;
        public void Write(string contents) => Contents = contents;
    }

    private static AppSettings LoadFrom(string json)
    {
        var original = AppSettings.Storage;
        AppSettings.Storage = new InMemoryStorage(json);
        try { return AppSettings.Load(); }
        finally { AppSettings.Storage = original; }
    }

    // The track condition is dry or wet since 2026-12-12: a setting saved
    // as "damp" (or anything else) loads as "dry". Mirrors the web test.
    [Theory]
    [InlineData("\"damp\"", "dry")]
    [InlineData("\"Damp\"", "dry")]
    [InlineData("\"monsoon\"", "dry")]
    [InlineData("null", "dry")]
    [InlineData("\"wet\"", "wet")]
    [InlineData("\"WET\"", "wet")]
    [InlineData("\"dry\"", "dry")]
    public void Load_MigratesTheCondition(string saved, string loaded)
    {
        var s = LoadFrom($$"""{ "Prediction": { "Car": "FJ", "Condition": {{saved}}, "LapWithinStint": 7 } }""");
        Assert.True(s.LoadedFromStorage);
        Assert.Equal(loaded, s.Prediction.Condition);
        Assert.Equal("FJ", s.Prediction.Car);
        Assert.Equal(7, s.Prediction.LapWithinStint);
    }

    [Fact]
    public void Load_DropsTargetsRememberedUnderDamp()
    {
        var s = LoadFrom("""
            {
              "Prediction": { "Condition": "damp" },
              "TargetMemory": {
                "FJ|DRY|damp": { "fl": { "TargetHotTemp": 70.0, "TargetHotPressure": 1.6 } },
                "FJ|DRY|dry": { "fl": { "TargetHotTemp": 75.0, "TargetHotPressure": 1.7 } },
                "FJ|DRY|wet": { "fl": { "TargetHotTemp": 60.0, "TargetHotPressure": 1.5 } },
                "Inferno 86||damp": { "rr": { "TargetHotTemp": 90.0, "TargetHotPressure": 2.0 } }
              }
            }
            """);
        Assert.Equal(new[] { "FJ|DRY|dry", "FJ|DRY|wet" }, s.TargetMemory.Keys.Order());
        Assert.Equal(1.7, s.TargetMemory["FJ|DRY|dry"]["fl"].TargetHotPressure);
    }

    [Fact]
    public void Load_ANullPredictionOrMemory_IsTheDefault()
    {
        var s = LoadFrom("""{ "Prediction": null, "TargetMemory": null }""");
        Assert.Equal("dry", s.Prediction.Condition);
        Assert.Empty(s.TargetMemory);
    }

    [Fact]
    public void CornerSettings_Defaults_AreSensible()
    {
        var s = new CornerSettings();

        Assert.Equal(20.0, s.CurrentTemp);
        Assert.Equal(80.0, s.TargetHotTemp);
        Assert.Equal(1.80, s.TargetHotPressure);
    }

    [Fact]
    public void AppSettings_Defaults_HasFourCorners()
    {
        var s = new AppSettings();

        Assert.NotNull(s.FrontLeft);
        Assert.NotNull(s.FrontRight);
        Assert.NotNull(s.RearLeft);
        Assert.NotNull(s.RearRight);
    }

    [Fact]
    public void AppSettings_TargetMemory_RoundTrips()
    {
        var original = new AppSettings();
        original.TargetMemory["Inferno 86|A052|dry"] = new()
        {
            ["fl"] = new CornerTargets { TargetHotTemp = 95.0, TargetHotPressure = 2.0 },
        };
        var json = JsonSerializer.Serialize(original, SettingsContext.Default.AppSettings);
        var back = JsonSerializer.Deserialize(json, SettingsContext.Default.AppSettings)!;
        Assert.Equal(2.0, back.TargetMemory["Inferno 86|A052|dry"]["fl"].TargetHotPressure);
        Assert.Equal(95.0, back.TargetMemory["Inferno 86|A052|dry"]["fl"].TargetHotTemp);
        // Older payloads without the block deserialize to an empty memory.
        var legacy = JsonSerializer.Deserialize("{\"Mode\":0}", SettingsContext.Default.AppSettings)!;
        Assert.Empty(legacy.TargetMemory);
    }

    [Fact]
    public void AppSettings_Defaults_ModeIsCircuitPrediction()
    {
        var s = new AppSettings();
        Assert.Equal(AppMode.CircuitPrediction, s.Mode);
        Assert.NotNull(s.Prediction);
        Assert.Equal("dry", s.Prediction.Condition);
    }

    [Fact]
    public void AppSettings_PredictionFields_RoundTrip()
    {
        var original = new AppSettings
        {
            Mode = AppMode.CircuitPrediction,
            Prediction = new PredictionSettings
            {
                Track = "tsukuba_2000",
                Car = "KK-SII",
                Condition = "wet",
                LapWithinStint = 7,
                AmbientTempC = 18.5,
                TrackTempC = 22.0,
                CloudCoverPct = 60.0,
            },
        };
        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<AppSettings>(json)!;

        Assert.Equal(AppMode.CircuitPrediction, deserialized.Mode);
        Assert.Equal("tsukuba_2000", deserialized.Prediction.Track);
        Assert.Equal("KK-SII", deserialized.Prediction.Car);
        Assert.Equal("wet", deserialized.Prediction.Condition);
        Assert.Equal(7, deserialized.Prediction.LapWithinStint);
        Assert.Equal(18.5, deserialized.Prediction.AmbientTempC);
        Assert.Equal(22.0, deserialized.Prediction.TrackTempC);
        Assert.Equal(60.0, deserialized.Prediction.CloudCoverPct);
    }

    [Fact]
    public void AppSettings_RoundTrip_PreservesValues()
    {
        var original = new AppSettings
        {
            FrontLeft = new CornerSettings { CurrentTemp = 15.0, TargetHotTemp = 90.0, TargetHotPressure = 2.10 },
            FrontRight = new CornerSettings { CurrentTemp = 16.0, TargetHotTemp = 91.0, TargetHotPressure = 2.11 },
            RearLeft = new CornerSettings { CurrentTemp = 17.0, TargetHotTemp = 92.0, TargetHotPressure = 2.12 },
            RearRight = new CornerSettings { CurrentTemp = 18.0, TargetHotTemp = 93.0, TargetHotPressure = 2.13 },
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<AppSettings>(json)!;

        Assert.Equal(15.0, deserialized.FrontLeft.CurrentTemp);
        Assert.Equal(90.0, deserialized.FrontLeft.TargetHotTemp);
        Assert.Equal(2.10, deserialized.FrontLeft.TargetHotPressure);
        Assert.Equal(18.0, deserialized.RearRight.CurrentTemp);
        Assert.Equal(93.0, deserialized.RearRight.TargetHotTemp);
        Assert.Equal(2.13, deserialized.RearRight.TargetHotPressure);
    }
}
