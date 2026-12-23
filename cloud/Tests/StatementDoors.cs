using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using InfernoCloud.Data;
using InfernoCloud.Schema;

namespace InfernoCloud.Tests;

internal sealed record Door(string Kind, string Caller, string Text)
{
    public override string ToString() => $"{Kind} | {Caller} | {Text}";
}

/// <summary>
/// Raw text leaves the data layer only by named doors (#443 K10.4, the statement check's second
/// rule), read from the compiled code of every assembly of ours as the statements are:
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><b>The way in</b> (<see cref="Transaction.WayInAsync{TRow}"/> and <see cref="Transaction.WayInWriteAsync{TRow}"/>):
/// called only from <see cref="DeviceDatabase"/>, <see cref="TeamDatabase"/> and <see cref="SystemDatabase"/> (#674, #678),
/// with text that is a literal at the call. The guard's transient writes and retention
/// cleanup must declare Ordinary. Its texts call the guard's functions, which the
/// statement check refuses in a statement; by ruling they are not statements, and this
/// list holds each of them and its classification.</item>
/// <item><b>The role a transaction takes</b> (<see cref="MainDatabase.InTransactionAsync{T}"/>): a
/// literal at every call, since it is written into the transaction's first line.</item>
/// <item><b>Text handed to the driver or the library</b> (a member of Npgsql, Dapper or
/// <c>System.Data.Common</c> that takes a command's text): a literal at the call, or one of two
/// named funnels, each read exactly: <c>Transaction.Command</c>, handed a statement's text only by
/// <c>Transaction.StatementCommand</c>, or the way in's text by the way in, and <c>MainDatabase.InTransactionAsync</c>'s first line, a literal around the
/// role (listed with the role as a hole, the role being held at every call above). One literal
/// is a door by ruling (#433, ruling 90): the one by which a transaction names who acts
/// (<see cref="Transaction.ActAsAsync"/>), its kind and id handed as parameters, for the trigger on
/// a membership to write into the audit row. The assembly
/// of the scripts (<c>Schema</c>: the roles and policy scripts, the catalog test, the migration
/// runner) sends text of its own making by design, its rules' queries and statements, and is out
/// of this rule's scope.</item>
/// </list>
/// Each literal is listed (<see cref="DoorsOfTheBuild"/>), and the test holds the list exactly, so
/// that a new door, or a new text through one, is seen in review. A reference to any of these that
/// is not a call (a delegate to it) is refused, since what it is handed cannot be read.
/// </remarks>
internal static partial class StatementScan
{
    public const string WayIn = "way in",
        WayInWrite = "way in ordinary write",
        RoleTaken = "role",
        Driver = "driver";

    private static readonly MethodInfo WayInMethod = typeof(Transaction).GetMethod(nameof(Transaction.WayInAsync), Declared)!;
    private static readonly MethodInfo WayInWriteMethod = typeof(Transaction).GetMethod(nameof(Transaction.WayInWriteAsync), Declared)!;
    private static readonly MethodInfo StatementCommand = typeof(Transaction).GetMethod("StatementCommand", Declared)!;
    private static readonly MethodInfo InTransaction = typeof(MainDatabase).GetMethod(nameof(MainDatabase.InTransactionAsync), Declared)!;
    private static readonly MethodInfo Command = typeof(Transaction).GetMethod("Command", Declared)!;

    public static (IReadOnlyList<Door> Doors, IReadOnlyList<string> Findings) DoorsOfTheBuild()
    {
        var doors = new List<Door>();
        var findings = new List<string>();
        foreach (var name in OursByTheManifests())
        {
            var (found, refused) = Doors(AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name)), typeof(TeamDatabase), typeof(SystemDatabase), typeof(DeviceDatabase));
            doors.AddRange(found);
            findings.AddRange(refused);
        }

        return ([.. doors.Distinct().OrderBy(door => door.ToString(), StringComparer.Ordinal)], findings);
    }

    public static (IReadOnlyList<Door> Doors, IReadOnlyList<string> Findings) Doors(Assembly assembly, params Type[] wayIn)
    {
        var doors = new List<Door>();
        var findings = new List<string>();
        var scripts = assembly == typeof(Roles).Assembly;
        foreach (var method in MethodsOf(assembly))
        {
            if (method.GetMethodBody()?.GetILAsByteArray() is not { } il)
            {
                continue;
            }

            var code = Decode(il);
            var stacks = Stacks(method, code);
            for (var index = 0; index < code.Count; index++)
            {
                if (code[index].Code.OperandType is not (OperandType.InlineMethod or OperandType.InlineTok))
                {
                    continue;
                }

                if (method.Module.ResolveMember((int)code[index].Operand, TypeArguments(method), MethodArguments(method)) is not MethodBase member)
                {
                    continue;
                }

                var caller = Outermost(method.DeclaringType!);
                var where = $"{caller.Name} ({method.DeclaringType!.Name}.{method.Name} at IL_{code[index].Offset:x4})";
                var called = code[index].Code == OpCodes.Call || code[index].Code == OpCodes.Callvirt || code[index].Code == OpCodes.Newobj;
                var wayInWrite = member.HasSameMetadataDefinitionAs(WayInWriteMethod);
                if (wayInWrite || member.HasSameMetadataDefinitionAs(WayInMethod))
                {
                    var way = $"Transaction.{member.Name}";
                    if (!called)
                    {
                        findings.Add($"{where} takes the way in ({way}) as a delegate, so what it is handed cannot be read");
                        continue;
                    }

                    if (!wayIn.Contains(caller))
                    {
                        findings.Add($"{where} calls the way in ({way}), which only {string.Join(" and ", wayIn.Select(type => type.Name))} may call");
                    }

                    if (wayInWrite)
                    {
                        var push = Pusher(stacks, index, Depth(member, "classification"));
                        if (push < 0 || Classify(code[push]) != Security.Ordinary)
                        {
                            findings.Add($"{where} hands the way in ({way}) a write without a constant Ordinary security classification");
                        }
                    }

                    if (TextAt(method, code, stacks, Pusher(stacks, index, Depth(member, "text"))) is (var text, false))
                    {
                        doors.Add(new Door(wayInWrite ? WayInWrite : WayIn, caller.Name, text));
                    }
                    else
                    {
                        findings.Add($"{where} hands the way in ({way}) text that is not a literal at the call");
                    }
                }
                else if (member.HasSameMetadataDefinitionAs(InTransaction))
                {
                    if (!called)
                    {
                        findings.Add($"{where} takes MainDatabase.InTransactionAsync as a delegate, so the role it is handed cannot be read");
                    }
                    else if (TextAt(method, code, stacks, Pusher(stacks, index, Depth(member, "role"))) is (var role, false))
                    {
                        doors.Add(new Door(RoleTaken, caller.Name, role));
                    }
                    else
                    {
                        findings.Add($"{where} hands MainDatabase.InTransactionAsync a role that is not a literal at the call");
                    }
                }
                else if (member.HasSameMetadataDefinitionAs(Command))
                {
                    var pusher = Pusher(stacks, index, Depth(member, "text"));
                    var ofAStatement =
                        method.HasSameMetadataDefinitionAs(StatementCommand)
                        && pusher >= 0
                        && code[pusher].Code.OperandType == OperandType.InlineMethod
                        && method.Module.ResolveMethod((int)code[pusher].Operand, TypeArguments(method), MethodArguments(method)) is
                        {
                            Name: "get_Text",
                            DeclaringType: { IsGenericType: true } statement,
                        }
                        && statement.GetGenericTypeDefinition() == typeof(Statement<,>);
                    var ofTheWayIn = (method.HasSameMetadataDefinitionAs(WayInMethod) || method.HasSameMetadataDefinitionAs(WayInWriteMethod))
                        && Argument(method, code, pusher)?.Name == "text";
                    if (!called || !(ofAStatement || ofTheWayIn))
                    {
                        findings.Add($"{where} hands Transaction.Command text that is neither a statement's nor the way in's");
                    }
                }
                else if (!scripts && Sink(member) is { } parameter)
                {
                    var sink = $"{member.DeclaringType!.Name}.{member.Name}";
                    if (!called)
                    {
                        findings.Add($"{where} takes {sink} as a delegate, so the text it is handed cannot be read");
                        continue;
                    }

                    var pusher = Pusher(stacks, index, member.GetParameters().Length - 1 - parameter.Position);
                    switch (TextAt(method, code, stacks, pusher))
                    {
                        case (var text, false):
                            doors.Add(new Door(Driver, caller.Name, text));
                            break;
                        case (var text, true) when Within(method, typeof(MainDatabase), nameof(MainDatabase.InTransactionAsync)):
                            doors.Add(new Door(Driver, caller.Name, text));
                            break;
                        case null when method.HasSameMetadataDefinitionAs(Command) && Argument(method, code, pusher)?.Name == "text":
                            break;
                        default:
                            findings.Add(
                                $"{where} hands {sink} text that is not a literal at the call: raw SQL leaves the data layer only by its named doors"
                            );
                            break;
                    }
                }
            }
        }

        return (doors, findings);
    }

    private static ParameterInfo? Sink(MethodBase member) =>
        member.DeclaringType?.Assembly.GetName().Name is "Npgsql" or "Dapper" or "System.Data.Common"
            ? member
                .GetParameters()
                .FirstOrDefault(parameter =>
                    parameter.ParameterType == typeof(string)
                    && (
                        member.Name == "set_CommandText"
                        || parameter.Name is "sql"
                        || (parameter.Name ?? "").Contains("command", StringComparison.OrdinalIgnoreCase)
                        || (parameter.Name ?? "").StartsWith("cmd", StringComparison.OrdinalIgnoreCase)
                    )
                )
            : null;

    private static int Depth(MethodBase member, string parameter) =>
        member.GetParameters().Length - 1 - member.GetParameters().Single(each => each.Name == parameter).Position;

    private static (string Text, bool Holes)? TextAt(MethodBase method, List<Instruction> code, int?[]?[]? stacks, int pusher)
    {
        if (pusher < 0)
        {
            return null;
        }

        if (code[pusher].Code == OpCodes.Ldstr)
        {
            return (method.Module.ResolveString((int)code[pusher].Operand), false);
        }

        if (
            code[pusher].Code != OpCodes.Call
            || method.Module.ResolveMethod((int)code[pusher].Operand, TypeArguments(method), MethodArguments(method)) is not { Name: nameof(string.Concat) } concat
            || concat.DeclaringType != typeof(string)
            || concat.GetParameters() is not { Length: >= 2 } parts
            || parts.Any(part => part.ParameterType != typeof(string))
        )
        {
            return null;
        }

        var text = "";
        for (var part = 0; part < parts.Length; part++)
        {
            var at = Pusher(stacks, pusher, parts.Length - 1 - part);
            text +=
                at >= 0 && code[at].Code == OpCodes.Ldstr ? method.Module.ResolveString((int)code[at].Operand)
                : Argument(method, code, at)?.Name is { } name ? $"{{{name}}}"
                : at >= 0 && code[at].Code == OpCodes.Ldfld ? $"{{{method.Module.ResolveField((int)code[at].Operand, TypeArguments(method), MethodArguments(method))!.Name}}}"
                : "{?}";
        }

        return (text, true);
    }

    private static ParameterInfo? Argument(MethodBase method, List<Instruction> code, int at)
    {
        if (at < 0)
        {
            return null;
        }

        var number = code[at].Code.Value switch
        {
            var value when value == OpCodes.Ldarg_0.Value => 0,
            var value when value == OpCodes.Ldarg_1.Value => 1,
            var value when value == OpCodes.Ldarg_2.Value => 2,
            var value when value == OpCodes.Ldarg_3.Value => 3,
            var value when value == OpCodes.Ldarg_S.Value || value == OpCodes.Ldarg.Value => (int)code[at].Operand,
            _ => -1,
        };
        var position = method.IsStatic ? number : number - 1;
        return number >= 0 && position >= 0 ? method.GetParameters()[position] : null;
    }

    private static int Pusher(int?[]?[]? stacks, int index, int depth) =>
        stacks?[index] is { } stack && depth < stack.Length ? stack[^(depth + 1)] ?? -1 : -1;

    private static int?[]?[]? Stacks(MethodBase method, List<Instruction> code)
    {
        var indexOf = code.Select((instruction, index) => (instruction.Offset, index)).ToDictionary(pair => pair.Offset, pair => pair.index);
        var stacks = new int?[]?[code.Count];
        var work = new Stack<(int Index, int?[] Stack)>();
        work.Push((0, []));
        foreach (var clause in method.GetMethodBody()!.ExceptionHandlingClauses)
        {
            int?[] handed = clause.Flags is ExceptionHandlingClauseOptions.Clause or ExceptionHandlingClauseOptions.Filter ? [null] : [];
            work.Push((indexOf[clause.HandlerOffset], handed));
            if (clause.Flags == ExceptionHandlingClauseOptions.Filter)
            {
                work.Push((indexOf[clause.FilterOffset], [null]));
            }
        }

        while (work.TryPop(out var item))
        {
            var (index, stack) = item;
            if (stacks[index] is { } known)
            {
                if (known.Length != stack.Length)
                {
                    return null;
                }

                var merged = known.Zip(stack, (first, second) => first == second ? first : null).ToArray();
                if (merged.SequenceEqual(known))
                {
                    continue;
                }

                stack = merged;
            }

            stacks[index] = stack;
            var instruction = code[index];
            if (Effect(method, instruction) is not var (pops, pushes) || pops > stack.Length)
            {
                return null;
            }

            int?[] after =
                instruction.Code == OpCodes.Dup ? [.. stack, stack[^1]]
                : instruction.Code == OpCodes.Leave || instruction.Code == OpCodes.Leave_S ? []
                : [.. stack[..^pops], .. Enumerable.Repeat<int?>(index, pushes)];
            foreach (var jump in instruction.Jumps)
            {
                work.Push((indexOf[jump], after));
            }

            if (instruction.Code.FlowControl is FlowControl.Next or FlowControl.Call or FlowControl.Cond_Branch or FlowControl.Break && index + 1 < code.Count)
            {
                work.Push((index + 1, after));
            }
        }

        return stacks;
    }

    private static (int Pops, int Pushes)? Effect(MethodBase method, Instruction instruction)
    {
        var code = instruction.Code;
        if (code == OpCodes.Ret)
        {
            return (method is MethodInfo { ReturnType: var returned } && returned != typeof(void) ? 1 : 0, 0);
        }

        if (code.StackBehaviourPop == StackBehaviour.Varpop || code.StackBehaviourPush == StackBehaviour.Varpush)
        {
            if (code.OperandType != OperandType.InlineMethod)
            {
                return null;
            }

            var called = method.Module.ResolveMethod((int)instruction.Operand, TypeArguments(method), MethodArguments(method))!;
            var newobj = code == OpCodes.Newobj;
            var pops = called.GetParameters().Length + (called.IsStatic || newobj ? 0 : 1);
            var pushes = newobj || (called is MethodInfo info && info.ReturnType != typeof(void)) ? 1 : 0;
            return (pops, pushes);
        }

        return (Count(code.StackBehaviourPop.ToString(), "Pop0"), Count(code.StackBehaviourPush.ToString(), "Push0"));

        static int Count(string behaviour, string none) => behaviour == none ? 0 : behaviour.Split('_').Length;
    }

    private static Type Outermost(Type type) => type.DeclaringType is { } outer ? Outermost(outer) : type;

    private static bool Within(MethodBase method, Type type, string name) =>
        Outermost(method.DeclaringType!) == type
        && (
            (method.Name == name && method.DeclaringType == type)
            || (method.Name == "MoveNext" && method.DeclaringType!.DeclaringType == type && method.DeclaringType.Name.StartsWith($"<{name}>", StringComparison.Ordinal))
        );
}
