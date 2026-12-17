namespace InfernoCloud.Data;

/// <summary>
/// The country of residence an account declares when it accepts an invitation (#434 B7): the two
/// letters of ISO 3166-1, and where the service is not offered. The service holds this list; the
/// invitation's page has a copy (<c>signin_web/invitation.js</c>), which a test holds equal.
/// </summary>
public static class Countries
{
    /// <summary>
    /// Every code ISO 3166-1 assigns, as of ISO/TC 46 N1127 (2024-02-29), from the time zone
    /// database's public-domain table (<c>iso3166.tab</c>). A code that is only reserved (UK, EU,
    /// EL, IC, EA, XK and the like) is not a country here.
    /// </summary>
    public static readonly IReadOnlySet<string> Assigned = new HashSet<string>(StringComparer.Ordinal)
    {
        "AD", "AE", "AF", "AG", "AI", "AL", "AM", "AO", "AQ", "AR", "AS", "AT", "AU", "AW", "AX",
        "AZ", "BA", "BB", "BD", "BE", "BF", "BG", "BH", "BI", "BJ", "BL", "BM", "BN", "BO", "BQ",
        "BR", "BS", "BT", "BV", "BW", "BY", "BZ", "CA", "CC", "CD", "CF", "CG", "CH", "CI", "CK",
        "CL", "CM", "CN", "CO", "CR", "CU", "CV", "CW", "CX", "CY", "CZ", "DE", "DJ", "DK", "DM",
        "DO", "DZ", "EC", "EE", "EG", "EH", "ER", "ES", "ET", "FI", "FJ", "FK", "FM", "FO", "FR",
        "GA", "GB", "GD", "GE", "GF", "GG", "GH", "GI", "GL", "GM", "GN", "GP", "GQ", "GR", "GS",
        "GT", "GU", "GW", "GY", "HK", "HM", "HN", "HR", "HT", "HU", "ID", "IE", "IL", "IM", "IN",
        "IO", "IQ", "IR", "IS", "IT", "JE", "JM", "JO", "JP", "KE", "KG", "KH", "KI", "KM", "KN",
        "KP", "KR", "KW", "KY", "KZ", "LA", "LB", "LC", "LI", "LK", "LR", "LS", "LT", "LU", "LV",
        "LY", "MA", "MC", "MD", "ME", "MF", "MG", "MH", "MK", "ML", "MM", "MN", "MO", "MP", "MQ",
        "MR", "MS", "MT", "MU", "MV", "MW", "MX", "MY", "MZ", "NA", "NC", "NE", "NF", "NG", "NI",
        "NL", "NO", "NP", "NR", "NU", "NZ", "OM", "PA", "PE", "PF", "PG", "PH", "PK", "PL", "PM",
        "PN", "PR", "PS", "PT", "PW", "PY", "QA", "RE", "RO", "RS", "RU", "RW", "SA", "SB", "SC",
        "SD", "SE", "SG", "SH", "SI", "SJ", "SK", "SL", "SM", "SN", "SO", "SR", "SS", "ST", "SV",
        "SX", "SY", "SZ", "TC", "TD", "TF", "TG", "TH", "TJ", "TK", "TL", "TM", "TN", "TO", "TR",
        "TT", "TV", "TW", "TZ", "UA", "UG", "UM", "US", "UY", "UZ", "VA", "VC", "VE", "VG", "VI",
        "VN", "VU", "WF", "WS", "YE", "YT", "ZA", "ZM", "ZW",
    };

    /// <summary>
    /// Where the service is not offered (#434 B7: the EEA, the United Kingdom and Switzerland),
    /// each code with why. The EEA is the European Union's 27 with Iceland, Liechtenstein and
    /// Norway. A country that is refused is refused with every territory of its own that has a
    /// code of its own, whatever law applies there and however few live there. Andorra, Monaco,
    /// San Marino and the Vatican are states of their own outside the EEA, and Antarctica (AQ) is
    /// nobody's: each is taken as any other code.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> NotOffered = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AT"] = "the European Union",
        ["BE"] = "the European Union",
        ["BG"] = "the European Union",
        ["HR"] = "the European Union",
        ["CY"] = "the European Union",
        ["CZ"] = "the European Union",
        ["DK"] = "the European Union",
        ["EE"] = "the European Union",
        ["FI"] = "the European Union",
        ["FR"] = "the European Union",
        ["DE"] = "the European Union",
        ["GR"] = "the European Union",
        ["HU"] = "the European Union",
        ["IE"] = "the European Union",
        ["IT"] = "the European Union",
        ["LV"] = "the European Union",
        ["LT"] = "the European Union",
        ["LU"] = "the European Union",
        ["MT"] = "the European Union",
        ["NL"] = "the European Union",
        ["PL"] = "the European Union",
        ["PT"] = "the European Union",
        ["RO"] = "the European Union",
        ["SK"] = "the European Union",
        ["SI"] = "the European Union",
        ["ES"] = "the European Union",
        ["SE"] = "the European Union",
        ["IS"] = "the European Economic Area",
        ["LI"] = "the European Economic Area",
        ["NO"] = "the European Economic Area",
        ["GB"] = "the United Kingdom",
        ["CH"] = "Switzerland",
        ["FO"] = "Denmark: the Faroe Islands",
        ["GL"] = "Denmark: Greenland",
        ["AX"] = "Finland: Åland",
        ["GF"] = "France: French Guiana",
        ["GP"] = "France: Guadeloupe",
        ["MQ"] = "France: Martinique",
        ["RE"] = "France: Réunion",
        ["YT"] = "France: Mayotte",
        ["MF"] = "France: Saint Martin",
        ["BL"] = "France: Saint Barthélemy",
        ["PM"] = "France: Saint Pierre and Miquelon",
        ["PF"] = "France: French Polynesia",
        ["NC"] = "France: New Caledonia",
        ["WF"] = "France: Wallis and Futuna",
        ["TF"] = "France: the French Southern and Antarctic Lands",
        ["AW"] = "the Netherlands: Aruba",
        ["CW"] = "the Netherlands: Curaçao",
        ["SX"] = "the Netherlands: Sint Maarten",
        ["BQ"] = "the Netherlands: Bonaire, Sint Eustatius and Saba",
        ["SJ"] = "Norway: Svalbard and Jan Mayen",
        ["BV"] = "Norway: Bouvet Island",
        ["GG"] = "the United Kingdom: Guernsey",
        ["JE"] = "the United Kingdom: Jersey",
        ["IM"] = "the United Kingdom: the Isle of Man",
        ["GI"] = "the United Kingdom: Gibraltar",
        ["AI"] = "the United Kingdom: Anguilla",
        ["BM"] = "the United Kingdom: Bermuda",
        ["IO"] = "the United Kingdom: the British Indian Ocean Territory",
        ["VG"] = "the United Kingdom: the British Virgin Islands",
        ["KY"] = "the United Kingdom: the Cayman Islands",
        ["FK"] = "the United Kingdom: the Falkland Islands",
        ["MS"] = "the United Kingdom: Montserrat",
        ["PN"] = "the United Kingdom: the Pitcairn Islands",
        ["SH"] = "the United Kingdom: Saint Helena, Ascension and Tristan da Cunha",
        ["GS"] = "the United Kingdom: South Georgia and the South Sandwich Islands",
        ["TC"] = "the United Kingdom: the Turks and Caicos Islands",
    };

    /// <summary>Why a declared country is refused, for the log (never the code itself), or null where it is taken.</summary>
    public static string? Refusal(string country) =>
        !Assigned.Contains(country) ? "not a country"
        : NotOffered.ContainsKey(country) ? "a country where the service is not offered"
        : null;
}
