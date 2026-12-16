namespace InfernoCloud.Data;

// Deleting an account (#434 B8; #443 K8; #433, rulings 100 and 104; slice 6): the account's own
// step, on its page, the one that cannot be undone.
public sealed partial class SignInDatabase
{
    /// <summary>
    /// An account deleted by its own pass, in one transaction, all or nothing:
    /// <list type="number">
    /// <item>the account's row held against its other steps (<see cref="SignInSql.HoldAccount"/>) once a
    /// plain read of the pass has named it, before any other row, and the pass read again: still the
    /// account's own, unexpired, and made by its passkey within the last two minutes
    /// (<see cref="SignInSql.PassIsFresh"/>); and the address the page showed, the account's address
    /// as it is now (<see cref="SignInSql.AddressOfAccount"/>), so that a fresh pass of another
    /// account, its passkey offered on a shared device, deletes nothing;</item>
    /// <item>its passkeys held (<see cref="SignInSql.HoldPasskeysOfAccount"/>), so that a sign-in under
    /// way ends first and none begins;</item>
    /// <item>the account named as who acts (<see cref="Actor.User"/>), so that every audit row names
    /// the account's own act;</item>
    /// <item>its memberships, in every team, live or not, read
    /// (<see cref="SignInAcrossTeamsSql.MembershipsOfAccountToDelete"/>): where one is a team's owner,
    /// the deletion is answered so and nothing is written (the team is handed over first);</item>
    /// <item>those memberships deleted by one statement that never deletes an owner's, as many as
    /// were read, each team's audit row the trigger's;</item>
    /// <item>in each of those teams, the pending invitations its person there made, revoked with
    /// the team's audit row for each (#433, ruling 104);</item>
    /// <item>its sign-ins' last uses deleted (<see cref="SignInSql.DeleteSignInUsesOfAccount"/>), which
    /// have no key to go by;</item>
    /// <item>the account deleted, one row, and with it by cascade its passkeys, sign-ins, passes,
    /// codes, events, recoveries and changes of address.</item>
    /// </list>
    /// What stays is the teams': the person rows and their names, the invitations to the account's
    /// address and the audit rows. What has no key to the account stays too, until slice 7's sweep:
    /// a ceremony whose state holds the address, and the ledger's entry. No mail is sent and no
    /// event written (it would go with the account).
    /// </summary>
    /// <remarks>
    /// The account is held first, as a recovery holds it (<c>for no key update</c>), so that every step
    /// that holds or shares it (a recovery, a change of address and its confirmation, a pick of a
    /// team, a code, a members step that names it) waits and then finds it gone. A sign-in takes no
    /// account row: it moves its passkey's counter, then writes the event of that use and its pass,
    /// each of which shares the account's key. Held whole at the start, the account would keep that share off while the deletion waits
    /// on the passkey the sign-in holds: a deadlock. So the deletion holds the passkeys next, which
    /// waits for a sign-in under way (its pass then goes with the account) and keeps off any later
    /// one, and takes the account whole only as it deletes it, when nothing that shares its key is
    /// left under way. Its memberships are read under the account's hold: a members step holds the
    /// accounts it names before any membership, and the deletion refuses where it deletes other
    /// memberships than it read. It takes no team's lock (<see cref="SignInSql.HoldTeam"/>), though it writes in several teams,
    /// because the account's hold is enough. Every step that writes a membership of an existing
    /// account, or an invitation made by one, holds or shares that account before anything else, so
    /// it ends before the deletion or finds the account gone; an acceptance by an existing account,
    /// an invitation's making and a team's hand-over must keep to it. The only other steps that touch
    /// the invitations the deletion revokes are a revocation and a removal by another member: they
    /// take their team's lock and then the invitation's row, and need nothing the deletion holds,
    /// so no two wait on each other.
    /// </remarks>
    /// <param name="pass">The SHA-256 of the account's pass.</param>
    /// <param name="address">The address the page showed, as an account keeps it.</param>
    /// <returns>What was deleted, or that the account owns a team (nothing written), or a refusal with its reason for the log.</returns>
    /// <exception cref="DatabaseException">The database refused or could not be reached.</exception>
    public Task<SignInStep<AccountDeletion>> DeleteAccountAsync(byte[] pass, string address, CancellationToken cancel) =>
        database.InTransactionAsync(Role, transaction => DeleteAsync(transaction, pass, address), cancel);

    /// <summary>The deletion, in a transaction of the sign-in service's (<see cref="DeleteAccountAsync"/>).</summary>
    internal static async Task<SignInStep<AccountDeletion>> DeleteAsync(Transaction transaction, byte[] pass, string address)
    {
        if (await HoldAccountOfPassAsync(transaction, pass, SignInSql.HoldAccount) is not { UserId: var user })
        {
            return Refuse<AccountDeletion>("the pass is not an account's pass that is unexpired");
        }

        if (!(await transaction.ReadOneAsync(SignInSql.PassIsFresh, PassFreshness.Of(pass))).IsTaken)
        {
            return Refuse<AccountDeletion>("the pass was not made within the last two minutes: deleting takes the passkey again");
        }

        if ((await transaction.ReadOneAsync(SignInSql.AddressOfAccount, new AccountId(user))).Email != address)
        {
            return Refuse<AccountDeletion>("the address the page showed is not the account's: another account's passkey, or the address changed since");
        }

        await transaction.ActAsAsync(Actor.User(user));
        var account = new AccountId(user);
        await transaction.ReadAsync(SignInSql.HoldPasskeysOfAccount, account);
        var memberships = await transaction.ReadAsync(SignInAcrossTeamsSql.MembershipsOfAccountToDelete, account);
        if (memberships.Any(each => each.Role == "owner"))
        {
            // Nothing is written by then; rolled back all the same, so that it stays so.
            transaction.Abandon();
            return new SignInStep<AccountDeletion>.Done(new AccountDeletion(user, Deleted: false, OwnsTeam: true, 0, 0));
        }

        if (await transaction.RunAsync(SignInAcrossTeamsSql.DeleteMembershipsOfAccount, account) != memberships.Count)
        {
            transaction.Abandon();
            return Refuse<AccountDeletion>("the account's memberships deleted were not those read under its lock");
        }

        var invitations = 0;
        foreach (var membership in memberships)
        {
            foreach (var revoked in await transaction.ReadAsync(SignInSql.RevokeInvitationsMadeBy, new InvitationsMadeBy(membership.TeamId, membership.PersonId, [])))
            {
                var audited = await transaction.RunAsync(
                    SignInSql.AuditRevocationByAccount,
                    new AccountRevocationAudit(membership.TeamId, Guid.CreateVersion7(), user, revoked.Id, $"role {revoked.Role}")
                );
                if (audited != 1)
                {
                    // Rolled back whole: an invitation is never left revoked without its audit row.
                    throw new DatabaseException($"a revocation's audit row was written {audited} times");
                }

                invitations++;
            }
        }

        await transaction.RunAsync(SignInSql.DeleteSignInUsesOfAccount, account);
        if (await transaction.RunAsync(SignInSql.DeleteAccount, account) != 1)
        {
            // Held since the start against every step that deletes it: rolled back whole.
            throw new DatabaseException("the account held for its deletion was not there to delete");
        }

        return new SignInStep<AccountDeletion>.Done(new AccountDeletion(user, Deleted: true, OwnsTeam: false, memberships.Count, invitations));
    }
}

/// <summary>What came of an account's deletion.</summary>
/// <param name="Account">The account.</param>
/// <param name="Deleted">Whether it was deleted; false only where it owns a team.</param>
/// <param name="OwnsTeam">Whether it owns a team, and so was not deleted: nothing was written.</param>
/// <param name="Memberships">Its memberships deleted, in every team.</param>
/// <param name="Invitations">The pending invitations its people made, revoked.</param>
public sealed record AccountDeletion(Guid Account, bool Deleted, bool OwnsTeam, int Memberships, int Invitations);
