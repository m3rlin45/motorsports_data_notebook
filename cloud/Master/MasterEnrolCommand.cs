using System.Security.Cryptography;
using InfernoCloud.Data;

namespace InfernoCloud.Master;

/// <summary>
/// <c>master-enrol</c> (#434 B9; slice 8, piece B2): how an operator's first key is let in, a
/// program of the master tool's code run as a Cloud Run job under the master tool's own login, and
/// started by hand (<c>infra/bootstrap/master_enrol.sh</c>):
/// <code>master/InfernoCloud.Master.dll enrol NAME TOKEN-SHA256-HEX [replace]</code>
/// It makes the operator account of the name if no live one has it, and an enrolment of the token's
/// hash for it, good for fifteen minutes, in one transaction (<see cref="MasterDatabase.EnrolAsync"/>).
/// The token is made on the operator's machine and never leaves it but in the link the script prints
/// there: the job is given its SHA-256 alone, which is all its execution record and its log can hold.
/// An account that has keys is enrolled only with <c>replace</c>, which removes its keys and ends its
/// sessions in the same transaction: the way back when both keys are lost.
/// <para>
/// Whoever holds the project's Owner role can run it, and the Owner can already do anything in the
/// project (#433, rulings 79 and 81): the master tool adds no way round that and claims none. It
/// ends with 0 when the enrolment is made, 1 when it is refused or fails, 2 on a usage error.
/// </para>
/// </summary>
public static class MasterEnrolCommand
{
    /// <summary>The command's name, the first argument the image is started with after the program.</summary>
    public const string Name = "enrol";

    /// <summary>The job's name, as its lines begin.</summary>
    private const string Job = "master-enrol";

    /// <summary>What a run's last line begins with when the enrolment is made, which the script waits for.</summary>
    public const string Made = $"{Job}: enrolment made";

    /// <summary>The word that asks for an account's keys to be replaced.</summary>
    public const string Replace = "replace";

    /// <summary>The longest name an operator account is given (0011's check).</summary>
    public const int NameLength = 100;

    /// <summary>Runs the command.</summary>
    /// <param name="arguments">What follows the command's name: the operator's name, the token's SHA-256 in hex, and <c>replace</c> or nothing.</param>
    /// <param name="open">Opens the main database as the program's login, or answers null where there is none.</param>
    /// <param name="output">Where it says what it did: the job's log.</param>
    /// <param name="cancel">Cancels the run.</param>
    /// <returns>The program's exit code.</returns>
    public static async Task<int> RunAsync(IReadOnlyList<string> arguments, Func<MainDatabase?> open, TextWriter output, CancellationToken cancel)
    {
        bool replace;
        string name, hex;
        switch (arguments)
        {
            case [var given, var hash]:
                (name, hex, replace) = (given, hash, false);
                break;
            case [var given, var hash, Replace]:
                (name, hex, replace) = (given, hash, true);
                break;
            default:
                output.WriteLine($"usage: {Name} NAME TOKEN-SHA256-HEX [{Replace}]");
                return 2;
        }

        // The name is printed to the job's log, so it may not be an address (the repository's rule):
        // no '@'.
        if (name.Length is 0 or > NameLength || name != name.Trim() || name.Any(c => char.IsControl(c) || c == '@'))
        {
            output.WriteLine(
                $"{Job}: refused: a name is 1 to {NameLength} characters, with no space at either end, no control character and no '@'. Nothing is made."
            );
            return 1;
        }

        if (hex.Length != 2 * SHA256.HashSizeInBytes || !hex.All(char.IsAsciiHexDigitLower))
        {
            output.WriteLine($"{Job}: refused: the token's hash is not {2 * SHA256.HashSizeInBytes} lower-case hex digits. Nothing is made.");
            return 1;
        }

        await using var database = open();
        if (database is null)
        {
            output.WriteLine($"{Job}: refused: this environment has no database. Nothing is made.");
            return 1;
        }

        try
        {
            var enrolment = await new MasterDatabase(database).EnrolAsync(name, Convert.FromHexString(hex), replace, cancel);
            switch (enrolment)
            {
                case Enrolment.HasKeys has:
                    output.WriteLine(
                        $"{Job}: refused: the operator {name} has {has.Keys} key(s); a further key is added in the master tool under a touch of one, "
                            + $"and both lost are replaced with '{Replace}'. Nothing is made."
                    );
                    return 1;
                case Enrolment.Made made:
                    if (made.AccountMade)
                    {
                        output.WriteLine($"{Job}: made the operator account {name}");
                    }

                    if (replace)
                    {
                        output.WriteLine($"{Job}: removed the operator {name}'s {made.KeysRemoved} key(s) and ended their sessions");
                    }

                    output.WriteLine($"{Made} for the operator {name}: open the link within 15 minutes");
                    return 0;
                default:
                    throw new InvalidOperationException($"An enrolment ended as {enrolment.GetType().Name}.");
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            output.WriteLine($"{Job}: cancelled. Nothing is made unless the transaction had committed.");
            return 1;
        }
        catch (DatabaseException failed)
        {
            output.WriteLine($"{Job}: failed: {failed.Message} Nothing is made.");
            return 1;
        }
    }
}
