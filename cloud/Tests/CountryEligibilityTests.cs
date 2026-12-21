using InfernoCloud.Data;

namespace InfernoCloud.Tests;

public sealed class CountryEligibilityTests
{
    private static readonly string[] Excluded =
    [
        // The European Union.
        "AT", "BE", "BG", "CY", "CZ", "DE", "DK", "EE", "ES", "FI", "FR", "GR", "HR", "HU",
        "IE", "IT", "LT", "LU", "LV", "MT", "NL", "PL", "PT", "RO", "SE", "SI", "SK",
        // The rest of the EEA, the United Kingdom and Switzerland.
        "IS", "LI", "NO", "GB", "CH",
        // Danish, Finnish, French, Dutch and Norwegian territories.
        "FO", "GL", "AX", "BL", "GF", "GP", "MF", "MQ", "NC", "PF", "PM", "RE", "TF", "WF", "YT",
        "AW", "BQ", "CW", "SX", "BV", "SJ",
        // Crown dependencies and British overseas territories.
        "GG", "IM", "JE", "AI", "BM", "FK", "GI", "GS", "IO", "KY", "MS", "PN", "SH", "TC", "VG",
    ];

    [Fact]
    public void EveryExcludedCodeIsRefused()
    {
        Assert.Equal(Excluded.Order(StringComparer.Ordinal), Countries.NotOffered.Keys.Order(StringComparer.Ordinal));
        Assert.All(Excluded, code => Assert.Equal("a country where the service is not offered", Countries.Refusal(code)));
    }

    [Fact]
    public void ReservedUserAssignedAndMalformedCodesAreRefused() =>
        Assert.All(
            new[] { "UK", "EU", "EL", "XK", "ZZ", "AA", "QM", "", "jp", "Jp", "JP ", "JPN", "J0" },
            code => Assert.Equal("not a country", Countries.Refusal(code))
        );

    [Fact]
    public void OtherCountriesAndTerritoriesAreTaken() =>
        Assert.All(
            new[] { "JP", "US", "CA", "AU", "NZ", "KR", "BR", "TR", "UA", "GU", "HK", "AD", "MC", "SM", "VA", "AQ" },
            code => Assert.Null(Countries.Refusal(code))
        );
}
