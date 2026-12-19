using System.Text.RegularExpressions;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// An audit entry's detail read into parts for the members page (#434 B9, <see cref="AuditDetails"/>):
/// each writer's shape by its action, every id put as the name of the team's person it is or as
/// "an id", a time as an instant, a support reason with commas kept whole, the operator's mark read
/// only where the operator wrote the entry, and anything else kept as a part not known.
/// </summary>
public sealed partial class AuditDetailsTests
{
    private static readonly Guid Kenji = Guid.Parse("01a28859-77a7-7c2b-b130-cb6d3a131403");
    private static readonly Guid KenjisPerson = Guid.Parse("01a28859-77a7-7a00-8000-000000000001");
    private static readonly Guid Hana = Guid.Parse("01a28859-77a7-7a00-8000-000000000002");
    private static readonly Guid Gone = Guid.Parse("01a28859-77a7-7a00-8000-0000000000ff");

    private static readonly Dictionary<(string Kind, Guid Id), string> Names = new()
    {
        [(AuditDetails.AccountId, Kenji)] = "Kenji Sato",
        [(AuditDetails.PersonId, KenjisPerson)] = "Kenji Sato",
        [(AuditDetails.PersonId, Hana)] = "Hana Mori",
    };

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")]
    private static partial Regex AnId();

    private static AuditDetail Part(string kind, string? text = null, string? name = null, DateTimeOffset? at = null) => new(kind, text, name, at);

    private static IReadOnlyList<AuditDetail> Of(string action, string detail, string actorKind = Actor.PersonKind) =>
        AuditDetails.Of(action, actorKind, detail, Names);

    [Fact]
    public void AMembershipsDetailIsReadPartByPartWithItsAccountNamedAndItsTimesAsInstants()
    {
        Assert.Equal(
            [
                Part(AuditDetails.Member, name: "Kenji Sato"),
                Part(AuditDetails.Role, "driver"),
                Part(AuditDetails.Scoped),
                Part(AuditDetails.Until, at: new DateTimeOffset(2026, 12, 19, 14, 51, 34, TimeSpan.Zero).AddTicks(4324190)),
                Part(AuditDetails.GuardiansConsent, at: new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero)),
                Part(AuditDetails.ConfirmedBy, name: "Hana Mori"),
            ],
            Of("membership changed", $"user {Kenji}, role driver, scoped, until 2026-12-19 06:51:34.432419-08, guardian's consent 2026-12-01 10:00:00+00, confirmed by {Hana}")
        );
    }

    [Fact]
    public void AnIdTheTeamHasNoPersonForIsAFormerMemberAndAnAccountIsNeverReadAsAPerson()
    {
        Assert.Equal(
            [Part(AuditDetails.Member), Part(AuditDetails.Role, "viewer")],
            Of("membership removed", $"user {Gone}, role viewer")
        );
        Assert.Equal(
            [Part(AuditDetails.Member), Part(AuditDetails.Role, "viewer")],
            Of("membership removed", $"user {KenjisPerson}, role viewer")
        );
        Assert.Equal([Part(AuditDetails.Person), Part(AuditDetails.Role, "admin")], Of("invitation made", $"person {Kenji}, role admin"));
    }

    /// <summary>
    /// A membership's account and its person, as the trigger names both, are one part: the member,
    /// named by the person, whom the team keeps after the membership is gone, and else by the
    /// account. An entry written before the trigger named the person has only the account.
    /// </summary>
    [Fact]
    public void AMembershipsPersonNamesItsMemberAfterTheMembershipIsGone()
    {
        Assert.Equal(
            [Part(AuditDetails.Member, name: "Kenji Sato"), Part(AuditDetails.Role, "driver")],
            Of("membership removed", $"user {Gone}, person {KenjisPerson}, role driver")
        );
        Assert.Equal(
            [Part(AuditDetails.Member, name: "Kenji Sato"), Part(AuditDetails.Role, "driver")],
            Of("membership made", $"user {Kenji}, person {Gone}, role driver")
        );
        Assert.Equal(
            [Part(AuditDetails.Member, name: "Hana Mori"), Part(AuditDetails.Role, "driver")],
            Of("membership changed", $"user {Kenji}, person {Hana}, role driver")
        );
        Assert.Equal([Part(AuditDetails.Member), Part(AuditDetails.Role, "driver")], Of("membership removed", $"user {Gone}, person {Gone}, role driver"));
        Assert.Equal([Part(AuditDetails.Person, name: "Kenji Sato"), Part(AuditDetails.Role, "driver")], Of("membership removed", $"person {KenjisPerson}, role driver"));
    }

    [Fact]
    public void ASupportReasonIsKeptWholeAndTheOperatorsMarkIsReadOnlyWhereTheOperatorWroteTheEntry()
    {
        const string Detail = "user {0}, role viewer, until 2026-12-19 06:51:34+05:30, support: Laps, sectors, and the rest, by the operator";
        var detail = string.Format(System.Globalization.CultureInfo.InvariantCulture, Detail, Kenji);
        var until = Part(AuditDetails.Until, at: new DateTimeOffset(2026, 12, 19, 6, 51, 34, TimeSpan.FromMinutes(330)));
        Assert.Equal(
            [Part(AuditDetails.Member, name: "Kenji Sato"), Part(AuditDetails.Role, "viewer"), until, Part(AuditDetails.Support, "Laps, sectors, and the rest"), Part(AuditDetails.ByTheOperator)],
            Of("membership made", detail, Actor.OperatorKind)
        );
        foreach (var kind in new[] { Actor.PersonKind, Actor.UserKind, "database role" })
        {
            Assert.Equal(
                [Part(AuditDetails.Member, name: "Kenji Sato"), Part(AuditDetails.Role, "viewer"), until, Part(AuditDetails.Support, "Laps, sectors, and the rest, by the operator")],
                Of("membership removed", detail, kind)
            );
        }

        Assert.Equal(
            [Part(AuditDetails.Support, "by the operator")],
            Of("membership made", "support: by the operator", Actor.OperatorKind)
        );
        Assert.Equal([Part(AuditDetails.Other, "by the operator")], Of("membership made", "by the operator", Actor.PersonKind));
    }

    [Theory]
    [InlineData("2026-12-19 06:51:34.432419-08", "2026-12-19T14:51:34.4324190+00:00")]
    [InlineData("2026-12-19 06:51:34-08", "2026-12-19T14:51:34.0000000+00:00")]
    [InlineData("2026-12-19 06:51:34.5+00", "2026-12-19T06:51:34.5000000+00:00")]
    [InlineData("2026-12-19 06:51:34+05:30", "2026-12-19T01:21:34.0000000+00:00")]
    [InlineData("2026-12-19 06:51:34.1-09:30", "2026-12-19T16:21:34.1000000+00:00")]
    public void ATimeTheDatabaseWroteIsReadInItsZone(string written, string utc)
    {
        Assert.Equal(utc, AuditDetails.TimeOf(written)?.ToUniversalTime().ToString("o", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("2026-13-40 06:51:34-08")]
    [InlineData("2026-12-19 06:51:34")]
    [InlineData("2026-12-19T06:51:34Z")]
    [InlineData("2026-12-19 06:51:34.1234567-08")]
    [InlineData("infinity")]
    public void AnythingElseIsNoTimeAndItsPartIsShownLabelled(string written)
    {
        Assert.Null(AuditDetails.TimeOf(written));
        Assert.Equal(
            [Part(AuditDetails.Member, name: "Kenji Sato"), Part(AuditDetails.Other, $"until {written}")],
            Of("membership made", $"user {Kenji}, until {written}")
        );
    }

    [Fact]
    public void AnInvitationsAndATeamsDetailsAreReadAndTheInvitationsIdIsNotShown()
    {
        Assert.Equal(
            [Part(AuditDetails.Role, "driver"), Part(AuditDetails.Person, name: "Kenji Sato"), Part(AuditDetails.Scoped), Part(AuditDetails.GuardiansConsent)],
            Of("invitation made", $"role driver, person {KenjisPerson}, scoped, a guardian's consent")
        );
        Assert.Equal([Part(AuditDetails.Role, "engineer")], Of("invitation revoked", "role engineer"));
        Assert.Equal(
            [Part(AuditDetails.Owner, name: "Hana Mori"), Part(AuditDetails.ByInvitation)],
            Of("team made", $"owner's person {Hana}, invited by invitation {Gone}", Actor.OperatorKind)
        );
    }

    [Fact]
    public void AFreeTextIsKeptWholeAndAnyOtherDetailIsOnePartNotKnownWithItsIdsNamedOrHidden()
    {
        Assert.Equal([Part(AuditDetails.Text, "from kenji@example.com to kenji, sato@example.org")], Of("address changed", "from kenji@example.com to kenji, sato@example.org"));
        Assert.Equal([Part(AuditDetails.Text, "by email")], Of("account recovered", "by email"));
        Assert.Equal([Part(AuditDetails.Why, "Session 14, and Kenji Sato's laps")], Of("support reader entered", $"Session 14, and {KenjisPerson}'s laps", "support reader"));
        Assert.Equal([Part(AuditDetails.Other, "marked by Hana Mori, for an id")], Of("team marked for deletion", $"marked by {Hana}, for {Gone}"));
        Assert.Equal(
            [Part(AuditDetails.Member, name: "Kenji Sato"), Part(AuditDetails.Role, "driver"), Part(AuditDetails.Other, "role pilot"), Part(AuditDetails.Other, "moved by Hana Mori")],
            Of("membership changed", $"user {Kenji}, role driver, role pilot, moved by {Hana}")
        );
        Assert.Equal([Part(AuditDetails.Other, "Kenji Sato")], Of("membership made", Kenji.ToString().ToUpperInvariant()));
        Assert.Empty(Of("membership made", ""));
        Assert.Empty(AuditDetails.Of("membership made", Actor.PersonKind, null, Names));
    }

    [Fact]
    public void EveryIdOfADetailIsFoundToBeNamedAndNoneIsLeftInAnyPart()
    {
        var detail = $"user {Kenji}, role driver, confirmed by {Hana}, and {Gone}";
        Assert.Equal([Kenji, Hana, Gone], AuditDetails.Ids(detail));
        Assert.Empty(AuditDetails.Ids(null));

        string[] details =
        [
            detail,
            $"support: {Gone}, {Kenji}, by the operator",
            $"owner's person {Gone}, invited by invitation {Gone}",
            $"{Gone}{Gone} {Gone}",
        ];
        foreach (var action in new[] { "membership made", "invitation made", "team made", "address changed", "support reader entered", "something new" })
        {
            foreach (var each in details)
            {
                Assert.All(
                    AuditDetails.Of(action, Actor.OperatorKind, each, Names),
                    part => Assert.False(AnId().IsMatch($"{part.Text} {part.Name}"), $"{action}: {each}")
                );
            }
        }
    }
}
