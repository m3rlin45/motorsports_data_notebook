using System.Globalization;
using System.Text.RegularExpressions;

namespace InfernoCloud.Data;

/// <summary>
/// A part of an audit entry's detail, as the members page puts words to it (#434 B9): what kind of
/// part it is, and its text, the name of the team's person it names, or its time, as the kind has
/// one. A part the service has no kind for is <see cref="AuditDetails.Other"/>, its text shown
/// labelled, never left out. No part holds an id: an id is a person's name, or "an id".
/// </summary>
/// <param name="Kind">What the part says: one of the kinds of <see cref="AuditDetails"/>.</param>
/// <param name="Text">Its text, for a role, a reason, a free text or a part not known; null for the others.</param>
/// <param name="Name">The name of the team's person it names, for a member, a person, an owner or who confirmed; null where the team has no such person (a former member).</param>
/// <param name="At">Its time, for an end or a guardian's consent; null for the others, and for a consent that says no time.</param>
public sealed record AuditDetail(string Kind, string? Text, string? Name, DateTimeOffset? At);

/// <summary>
/// An audit entry's detail, read into parts by its action (#434 B9). The writers' shapes are fixed:
/// <list type="bullet">
/// <item>a membership's trigger: <c>user &lt;account&gt;[, person &lt;person&gt;], role &lt;role&gt;[, scoped][, until &lt;time&gt;][, support: &lt;reason&gt;][, by the operator][, guardian's consent &lt;time&gt;][, confirmed by &lt;person&gt;]</c>;</item>
/// <item>an invitation made: <c>role &lt;role&gt;, person &lt;person&gt;[, scoped][, a guardian's consent]</c>; one revoked: <c>role &lt;role&gt;</c>;</item>
/// <item>a team made: <c>owner's person &lt;person&gt;, invited by invitation &lt;invitation&gt;</c>;</item>
/// <item>a change of address, an account recovered: a free text; the support reader's entry: its reason.</item>
/// </list>
/// A membership's account and its person (written since the trigger names the person) are one
/// part, the member, named by the person where the team has them, which it does after the
/// membership is gone, and else by the account's membership. Any other action's detail is one part
/// not known. A part of a known shape that does not read as
/// one is a part not known too, so nothing is left out and nothing throws. A support reason is free
/// text and may hold ", ": it runs to the end of the detail, but for a last "by the operator",
/// which is read as the operator's only where the operator wrote the entry, so that a reason typed
/// by a member cannot make support seem to have been let in by Inferno Racing. A time is the
/// database's text of a time with its zone (<c>2026-12-19 06:51:34.432419-08</c>), answered as an
/// instant for the page to show in the reader's own zone. Every id left in a text is put as the
/// name of the team's person it is, or else as "an id".
/// </summary>
internal static partial class AuditDetails
{
    /// <summary>The account of a membership (<c>user</c>), by its person's name.</summary>
    internal const string Member = "member";

    /// <summary>The person an invitation was made for.</summary>
    internal const string Person = "person";

    /// <summary>The person a team was made with as its owner.</summary>
    internal const string Owner = "owner";

    /// <summary>The owner invited by an invitation (whose id is not shown).</summary>
    internal const string ByInvitation = "by invitation";

    /// <summary>A role: owner, admin, engineer, driver or viewer.</summary>
    internal const string Role = "role";

    /// <summary>Scoped.</summary>
    internal const string Scoped = "scoped";

    /// <summary>When a membership ends.</summary>
    internal const string Until = "until";

    /// <summary>Why support was let in.</summary>
    internal const string Support = "support";

    /// <summary>Support let in by Inferno Racing, in an entry the operator wrote.</summary>
    internal const string ByTheOperator = "by the operator";

    /// <summary>A guardian's consent, and when it was confirmed where the part says.</summary>
    internal const string GuardiansConsent = "guardian's consent";

    /// <summary>The person who confirmed a guardian's consent.</summary>
    internal const string ConfirmedBy = "confirmed by";

    /// <summary>A free text, shown as it is (a change of address, an account recovered).</summary>
    internal const string Text = "text";

    /// <summary>Why the support reader read the team.</summary>
    internal const string Why = "why";

    /// <summary>A part with no kind here, shown labelled.</summary>
    internal const string Other = "other";

    /// <summary>A person's id, by <c>team.person</c>.</summary>
    internal const string PersonId = "person";

    /// <summary>An account's id, by its membership of the team.</summary>
    internal const string AccountId = "account";

    [GeneratedRegex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", RegexOptions.CultureInvariant)]
    private static partial Regex AnId();

    [GeneratedRegex(@"^(?<name>user|person|owner's person|invited by invitation|confirmed by) (?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})$", RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    [GeneratedRegex(@"^(?<date>\d{4}-\d{2}-\d{2}) (?<time>\d{2}:\d{2}:\d{2}(?:\.\d{1,6})?)(?<sign>[+-])(?<hours>\d{2})(?::(?<minutes>\d{2}))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ATime();

    private const string SupportPrefix = "support: ";

    /// <summary>Every id the details hold, to be named by the team's people.</summary>
    public static IEnumerable<Guid> Ids(string? detail) =>
        detail is null ? [] : AnId().Matches(detail).Select(found => Guid.Parse(found.Value, CultureInfo.InvariantCulture));

    /// <summary>The parts of an entry's detail, in the order written; none where it says nothing.</summary>
    /// <param name="action">The entry's action.</param>
    /// <param name="actorKind">Who wrote it, by kind, as written.</param>
    /// <param name="detail">Its detail, as written.</param>
    /// <param name="names">The names of the team's people the details name, by the kind of id (<see cref="PersonId"/>, <see cref="AccountId"/>) and the id.</param>
    public static IReadOnlyList<AuditDetail> Of(string action, string actorKind, string? detail, IReadOnlyDictionary<(string Kind, Guid Id), string> names)
    {
        if (string.IsNullOrEmpty(detail))
        {
            return [];
        }

        return action switch
        {
            "membership made" or "membership changed" or "membership removed" => OneMember(Fields(detail, actorKind, names, supportIn: true)),
            "invitation made" or "invitation revoked" or "team made" => Fields(detail, actorKind, names, supportIn: false),
            "address changed" or "account recovered" => [new(Text, Scrubbed(detail, names), null, null)],
            "support reader entered" => [new(Why, Scrubbed(detail, names), null, null)],
            _ => [new(Other, Scrubbed(detail, names), null, null)],
        };
    }

    /// <summary>A membership's parts with its account and its person as one part, the member, where both are written.</summary>
    private static List<AuditDetail> OneMember(List<AuditDetail> parts)
    {
        var account = parts.FindIndex(part => part.Kind == Member);
        var person = parts.FindIndex(part => part.Kind == Person);
        if (account < 0 || person < 0)
        {
            return parts;
        }

        parts[account] = parts[account] with { Name = parts[person].Name ?? parts[account].Name };
        parts.RemoveAt(person);
        return parts;
    }

    private static List<AuditDetail> Fields(string detail, string actorKind, IReadOnlyDictionary<(string Kind, Guid Id), string> names, bool supportIn)
    {
        var parts = detail.Split(", ");
        var read = new List<AuditDetail>();
        for (var at = 0; at < parts.Length; at++)
        {
            if (supportIn && parts[at].StartsWith(SupportPrefix, StringComparison.Ordinal))
            {
                var end = parts.Length;
                var byTheOperator = actorKind == Actor.OperatorKind && end - 1 > at && parts[end - 1] == ByTheOperator;
                if (byTheOperator)
                {
                    end--;
                }

                read.Add(new(Support, Scrubbed(string.Join(", ", parts[at..end])[SupportPrefix.Length..], names), null, null));
                if (byTheOperator)
                {
                    read.Add(new(ByTheOperator, null, null, null));
                }

                break;
            }

            read.Add(Field(parts[at], actorKind, names));
        }

        return read;
    }

    private static AuditDetail Field(string part, string actorKind, IReadOnlyDictionary<(string Kind, Guid Id), string> names)
    {
        if (Named().Match(part) is { Success: true } named)
        {
            var id = Guid.Parse(named.Groups["id"].Value, CultureInfo.InvariantCulture);
            return named.Groups["name"].Value switch
            {
                "user" => new(Member, null, names.GetValueOrDefault((AccountId, id)), null),
                "person" => new(Person, null, names.GetValueOrDefault((PersonId, id)), null),
                "owner's person" => new(Owner, null, names.GetValueOrDefault((PersonId, id)), null),
                "confirmed by" => new(ConfirmedBy, null, names.GetValueOrDefault((PersonId, id)), null),
                _ => new(ByInvitation, null, null, null),
            };
        }

        if (part.StartsWith("role ", StringComparison.Ordinal) && part[5..] is "owner" or "admin" or "engineer" or "driver" or "viewer")
        {
            return new(Role, part[5..], null, null);
        }

        if (part == Scoped)
        {
            return new(Scoped, null, null, null);
        }

        if (part.StartsWith("until ", StringComparison.Ordinal) && TimeOf(part["until ".Length..]) is { } until)
        {
            return new(Until, null, null, until);
        }

        if (part == ByTheOperator && actorKind == Actor.OperatorKind)
        {
            return new(ByTheOperator, null, null, null);
        }

        if (part.StartsWith("guardian's consent ", StringComparison.Ordinal) && TimeOf(part["guardian's consent ".Length..]) is { } consent)
        {
            return new(GuardiansConsent, null, null, consent);
        }

        if (part == "a guardian's consent")
        {
            return new(GuardiansConsent, null, null, null);
        }

        return new(Other, Scrubbed(part, names), null, null);
    }

    /// <summary>A time as the database writes one with its zone, as an instant; null for any other text.</summary>
    internal static DateTimeOffset? TimeOf(string text)
    {
        if (ATime().Match(text) is not { Success: true } found)
        {
            return null;
        }

        var written = $"{found.Groups["date"].Value}T{found.Groups["time"].Value}{found.Groups["sign"].Value}{found.Groups["hours"].Value}:{(found.Groups["minutes"].Success ? found.Groups["minutes"].Value : "00")}";
        return DateTimeOffset.TryParseExact(written, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFzzz", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at : null;
    }

    /// <summary>A text with every id in it put as the name of the team's person it is, or as "an id".</summary>
    internal static string Scrubbed(string text, IReadOnlyDictionary<(string Kind, Guid Id), string> names) =>
        AnId()
            .Replace(
                text,
                found =>
                {
                    var id = Guid.Parse(found.Value, CultureInfo.InvariantCulture);
                    return names.GetValueOrDefault((PersonId, id)) ?? names.GetValueOrDefault((AccountId, id)) ?? "an id";
                }
            );
}
