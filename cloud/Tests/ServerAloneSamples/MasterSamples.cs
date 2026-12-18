using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>
/// The master tool's statements (#434 B9; slice 8, piece B2), sent as its role for the first
/// operator: each must touch that operator's rows alone, the second operator's being the other side
/// (<see cref="TwoTeams.OtherOf"/>). The registry of teams is every team's, by design: the master
/// tool is the operator's, and no team's.
/// </summary>
internal sealed class MasterSamples : SampleFile
{
    public override IEnumerable<Sample> Of(TwoTeams world)
    {
        var one = world.OperatorOne;
        var account = new OperatorId(one.Account);
        var now = DateTime.UtcNow;
        return
        [
            Reads(MasterSql.HoldAccountByName, new OperatorName(one.Name), new OperatorRow(one.Account)),
            Writes(MasterSql.MakeAccount, new NewOperator(Guid.CreateVersion7(), "Operator three"), 1),
            Reads(MasterSql.KeyCountOf, account, new KeyCount(1)),
            Writes(MasterSql.RemoveKeys, account, 1),
            Writes(MasterSql.EndSessionsOf, account, 1),
            Writes(MasterSql.CloseEnrolmentsOf, account, 1),
            Writes(MasterSql.MakeEnrolment, new NewEnrolment(Guid.CreateVersion7(), one.Account, World.MadeUp(), false, now, now + MasterDatabase.EnrolmentLifetime), 1),
            Writes(
                MasterSql.BeginCeremony,
                new NewCeremony(
                    Guid.CreateVersion7(),
                    "key approval",
                    "a new state",
                    one.Account,
                    null,
                    one.Session,
                    null,
                    now,
                    now + MasterDatabase.CeremonyLifetime
                ),
                1
            ),
            Reads(
                MasterSql.SpendCeremony,
                new CeremonyToSpend(one.Approval, "key approval", one.Session),
                new SpentOperatorCeremony(one.State, one.Account, null)
            ),
            // An enrolment opens for an account with no key: the first operator's key is taken away first.
            new Prepared<TokenHash, EnrolmentRow>(
                MasterSql.EnrolmentToOpen,
                "delete from operator.operator_credential where id = @id",
                one.Key,
                new TokenHash(one.EnrolmentHash),
                new EnrolmentRow(one.Enrolment, one.Account, one.Name)
            ),
            Reads(MasterSql.HoldEnrolment, new EnrolmentId(one.Enrolment), new EnrolmentHeld(one.Account)),
            Reads(MasterSql.HoldAccount, account, new OperatorRow(one.Account)),
            Reads(MasterSql.AccountExists, new AccountId(one.Account), new Taken(true)),
            Reads(MasterSql.AccountOfKey, new CredentialKey(one.CredentialId), new KeyOwner(one.Account)),
            Reads(MasterSql.KeyOfAccount, new PasskeyKey(one.Account, one.CredentialId), new StoredPasskey(one.PublicKey, 5, false, world.When)),
            Reads(MasterSql.KeysForLibrary, account, new KeptPasskey(one.CredentialId, one.PublicKey, 5, false, world.When)),
            Reads(MasterSql.FreePlaceOf, account, new FreePlace(2)),
            Writes(
                MasterSql.SaveKey,
                new NewKey(Guid.CreateVersion7(), one.Account, 2, World.MadeUp(), World.MadeUp(), 0, false, ["usb", "nfc"]),
                1
            ),
            Reads(MasterSql.MoveKeyCount, new PasskeyUse(one.Account, one.CredentialId, 6), new PasskeyRow(one.Key)),
            Reads(MasterSql.KeysShown, account, new KeyShown(1, world.When, null)),
            Writes(MasterSql.MakeSession, new NewSession(Guid.CreateVersion7(), one.Account, World.MadeUp(), now, now + MasterDatabase.SessionLifetime), 1),
            Reads(MasterSql.HoldAccountOfSession, new TokenHash(one.SessionHash), new OperatorRow(one.Account)),
            Reads(MasterSql.SessionOf, new TokenHash(one.SessionHash), new SessionRow(one.Session, one.Account, one.Name)),
            Writes(MasterSql.EndSession, new TokenHash(one.SessionHash), 1),
            Reads(MasterSql.Teams, None.Value, new RegisteredTeam(world.A.Team, "alpha", "active"), new RegisteredTeam(world.B.Team, "bravo", "active")),
            // The operator's actions (part C): the support list is the tool's to read whole, as the registry is.
            Reads(MasterSql.NameOnList, new SupportPersonOnList(world.SupportPerson), new ListedName("Support of the list")),
            Reads(MasterSql.SupportList, None.Value, new ListedPerson(world.SupportPerson, "Support of the list")),
            Reads(MasterSql.TeamOnRegistry, new TeamAt(world.A.Team), new ListedName("alpha")),
            Writes(
                MasterSql.AskAction,
                new NewAction(Guid.CreateVersion7(), one.Account, one.Session, "make team", null, null, "Team three", null, null, "a new state"),
                1
            ),
            Writes(MasterSql.AskAddress, new NewActionAddress(one.Waiting, "owner@three.example", "Owner of three"), 1),
            Reads(
                MasterSql.HoldActionToApprove,
                new ActionToApprove(one.Action, one.Account, one.Session),
                new ActionHeld("make team", one.State, one.TeamName, null, one.Address, "Owner of the team", null, null, null, null, null)
            ),
            Writes(MasterSql.ApproveAction, new ActionApproval(one.Action, one.Key), 1),
            Reads(
                MasterSql.Actions,
                account,
                new ActionRow(one.Action, "make team", one.Name, one.TeamName, null, null, null, null, world.Later.AddMinutes(-5), true, null, null, null, null, null),
                new ActionRow(
                    one.Waiting,
                    "support person remove",
                    one.Name,
                    null,
                    null,
                    "Support of the list",
                    null,
                    null,
                    world.When.AddMinutes(-1),
                    false,
                    world.When,
                    null,
                    null,
                    null,
                    null
                ),
                new ActionRow(
                    one.Running,
                    "support person add",
                    one.Name,
                    $"Support of {one.Name}",
                    null,
                    null,
                    null,
                    null,
                    world.When.AddMinutes(-3),
                    false,
                    world.When.AddMinutes(-2),
                    world.When.AddMinutes(-1),
                    null,
                    null,
                    null
                )
            ),
        ];
    }

    /// <summary>
    /// A read whose one run needs the world changed first: <paramref name="change"/>, run by the
    /// superuser on the row named and committed, then the statement, sent as the master tool sends it.
    /// </summary>
    private sealed class Prepared<TArguments, TRow>(Statement<TArguments, TRow> statement, string change, Guid id, TArguments arguments, TRow row)
        : Sample
        where TArguments : notnull
    {
        public override object Statement => statement;

        public override int Runs => 1;

        public override Answered Expected(int run) => Answered.OfRows([row]);

        public override async Task<Answered> SendAsync(Senders senders, Sender sender, int run)
        {
            if (sender != Sender.Master)
            {
                throw new InvalidOperationException("the master tool's statements are sent by the master tool alone");
            }

            await senders.AsSuperuserAsync(change, ("id", id));
            return Answered.OfRows(await senders.AsMasterAsync(transaction => transaction.ReadAsync(statement, arguments)));
        }
    }
}
