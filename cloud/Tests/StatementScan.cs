using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Text.Json;
using InfernoCloud.Data;

namespace InfernoCloud.Tests;

/// <summary>A statement as the build holds it, which the statement check plans (<see cref="StatementCheck"/>).</summary>
/// <param name="Name">The statements file's class and the field it is kept in (<c>SignInSql.InviteOwner</c>), or where it is made.</param>
/// <param name="File">The source file it is written in, from the compiler's symbols; relative to <c>cloud/</c>.</param>
/// <param name="Text">Its text, as compiled.</param>
/// <param name="Arguments">Its argument record (<see cref="None"/> for none).</param>
/// <param name="Row">Its row record (<see cref="None"/> for none); null only for a statement of the tests' own, whose columns are not held to a record.</param>
/// <param name="CrossesTeams">Whether it is written in the file of the statements that cross teams by design (<see cref="StatementScan.AcrossTeamsFile"/>).</param>
/// <param name="IsMembershipWrite">
/// Whether it is made into a <see cref="MembershipWrite{TArguments}"/> as it is made, which only a
/// transaction that has named who acts sends.
/// </param>
internal sealed record FoundStatement(string Name, string File, string Text, Type Arguments, Type? Row, bool CrossesTeams = false, bool IsMembershipWrite = false)
{
    public override string ToString() => $"{Name} ({File})";
}

/// <summary>
/// Finds every statement the build holds (#443 K10.4): every call to <see cref="Statement{TArguments, TRow}.Of"/>
/// in the compiled code of every assembly of ours that a program's build manifest names, wherever it
/// is written, read with its text, its records and its source file. Nothing here is typed in: which
/// assemblies are ours is the manifests' (given two by name, the review's prototype missed a third
/// library that held a statement), and a new statements file is found with no line written for it.
/// </summary>
/// <remarks>
/// A statement's text must be a literal at the call (the analyser holds the argument to a constant,
/// CA1857, which the compiler writes as the instruction before the call). A use of the factory that
/// is not such a call (a delegate to it, say) is a finding, since its text cannot be read.
/// </remarks>
internal static partial class StatementScan
{
    /// <summary>
    /// The one file whose statements cross teams by design (#443 K10.4: "a short file of their own,
    /// read by the owner"): its statements are not held to <c>@team</c>, and nothing else is spared
    /// them. It is the file of that name beside <c>Statement.cs</c> in the data layer, told by the
    /// compiler's symbols, so a part of the class written in another file is not spared.
    /// </summary>
    public const string AcrossTeamsFile = "SignInAcrossTeamsSql.cs";

    private const BindingFlags Declared =
        BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => (OpCode)field.GetValue(null)!)
        .ToDictionary(code => code.Value);

    /// <summary>The folder of <c>cloud/</c>, which a statement's file is named from.</summary>
    private static readonly Lazy<string> Cloud = new(() =>
        Path.GetDirectoryName(Path.GetDirectoryName(SourceOf(typeof(Statement<,>)))!)!
    );

    /// <summary>The folder of <c>cloud/</c> in the source the build was compiled from.</summary>
    public static string CloudFolder => Cloud.Value;

    /// <summary>Every statement of the build, and what the scan refuses in how one is made.</summary>
    public static (IReadOnlyList<FoundStatement> Statements, IReadOnlyList<string> Findings) OfTheBuild()
    {
        var statements = new List<FoundStatement>();
        var findings = new List<string>();
        foreach (var name in OursByTheManifests())
        {
            var (found, refused) = Scan(AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name)));
            statements.AddRange(found);
            findings.AddRange(refused);
        }

        return (statements, findings);
    }

    /// <summary>
    /// Our own assemblies, as the build manifests of our projects beside the tests name them (each
    /// names itself and every project of ours it reaches), the tests' own manifest left unread. No
    /// project of ours refers to the tests, so neither the tests nor a project only the tests reach
    /// is named: the statements the tests make to test with (a guard call in <c>WebApiTests</c>, the
    /// planted ones here) are never swept, by how the build is made and not by a name; and the
    /// tests' own assembly is also left out by identity, being the one this scan is compiled into.
    /// </summary>
    public static IReadOnlyList<string> OursByTheManifests()
    {
        var tests = typeof(StatementScan).Assembly.GetName().Name!;
        var ours = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var path in Directory.GetFiles(AppContext.BaseDirectory, "*.deps.json").Where(path => Path.GetFileName(path) != $"{tests}.deps.json"))
        {
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(path));
            foreach (var library in manifest.RootElement.GetProperty("libraries").EnumerateObject())
            {
                if (library.Value.GetProperty("type").GetString() == "project")
                {
                    ours.Add(library.Name[..library.Name.IndexOf('/')]);
                }
            }
        }

        ours.Remove(tests);
        return [.. ours];
    }

    /// <summary>The statements one assembly makes, and what the scan refuses in how they are made.</summary>
    public static (IReadOnlyList<FoundStatement> Statements, IReadOnlyList<string> Findings) Scan(Assembly assembly)
    {
        var statements = new List<FoundStatement>();
        var findings = new List<string>();
        using var symbols = Symbols.Of(assembly);
        foreach (var method in MethodsOf(assembly))
        {
            if (method.GetMethodBody()?.GetILAsByteArray() is not { } il)
            {
                continue;
            }

            var code = Decode(il);
            for (var index = 0; index < code.Count; index++)
            {
                if (!IsTheFactory(code[index], method))
                {
                    continue;
                }

                var where = $"{method.DeclaringType?.Name}.{method.Name} at IL_{code[index].Offset:x4}";
                var made = (MethodBase)method.Module.ResolveMember((int)code[index].Operand, TypeArguments(method), MethodArguments(method))!;
                var records = made.DeclaringType!.GetGenericArguments();
                if (code[index].Code != OpCodes.Call || index == 0 || code[index - 1].Code != OpCodes.Ldstr)
                {
                    findings.Add($"{where} makes a statement whose text is not a literal at the call, so its text cannot be read");
                    continue;
                }

                if (records.Any(record => record.ContainsGenericParameters))
                {
                    findings.Add($"{where} makes a statement whose records are a type parameter, so its arguments cannot be typed");
                    continue;
                }

                var text = method.Module.ResolveString((int)code[index - 1].Operand);

                // Made into a membership's statement by the instruction right after: the one
                // expression MembershipWrite asks for.
                var membership = index + 1 < code.Count && IsAMembershipWrite(code[index + 1], method);
                var stored = index + (membership ? 2 : 1);
                var name =
                    stored < code.Count && code[stored].Code == OpCodes.Stsfld
                        ? method.Module.ResolveField((int)code[stored].Operand, TypeArguments(method), MethodArguments(method)) is { } field
                            ? $"{field.DeclaringType!.Name}.{field.Name}"
                            : where
                        : where;
                var file = symbols.FileOf(method, code[index - 1].Offset);
                statements.Add(
                    new FoundStatement(
                        name,
                        Path.GetRelativePath(Cloud.Value, file),
                        text,
                        records[0],
                        records[1],
                        CrossesTeams: file == Path.Combine(Path.GetDirectoryName(SourceOf(typeof(Statement<,>)))!, AcrossTeamsFile),
                        IsMembershipWrite: membership
                    )
                );
            }
        }

        return (statements, findings);
    }

    /// <summary>Whether an instruction names the factory of statements.</summary>
    private static bool IsTheFactory(Instruction instruction, MethodBase method) =>
        instruction.Code.OperandType is OperandType.InlineMethod or OperandType.InlineTok
        && method.Module.ResolveMember((int)instruction.Operand, TypeArguments(method), MethodArguments(method)) is MethodBase
        {
            Name: nameof(Statement<,>.Of),
            DeclaringType: { IsGenericType: true } type,
        }
        && type.GetGenericTypeDefinition() == typeof(Statement<,>);

    /// <summary>Whether an instruction makes a <see cref="MembershipWrite{TArguments}"/> of the statement it is handed.</summary>
    private static bool IsAMembershipWrite(Instruction instruction, MethodBase method) =>
        instruction.Code == OpCodes.Newobj
        && method.Module.ResolveMethod((int)instruction.Operand, TypeArguments(method), MethodArguments(method)) is { DeclaringType: { IsGenericType: true } type }
        && type.GetGenericTypeDefinition() == typeof(MembershipWrite<>);

    /// <summary>Every method with a body: of every type, nested and compiler-made ones included, and of the module.</summary>
    private static IEnumerable<MethodBase> MethodsOf(Assembly assembly) =>
        assembly
            .GetTypes()
            .SelectMany(type =>
                type.GetMethods(Declared)
                    .Cast<MethodBase>()
                    .Concat(type.GetConstructors(Declared))
                    .Concat(type.TypeInitializer is { } initializer ? [initializer] : [])
                    .Distinct()
            )
            .Concat(assembly.ManifestModule.GetMethods(Declared));

    private static Type[]? TypeArguments(MethodBase method) =>
        method.DeclaringType is { IsGenericType: true } type ? type.GetGenericArguments() : null;

    private static Type[]? MethodArguments(MethodBase method) =>
        method is MethodInfo { IsGenericMethod: true } generic ? generic.GetGenericArguments() : null;

    /// <summary>The source file of a type, from the first sequence point of a method of its.</summary>
    private static string SourceOf(Type type)
    {
        using var symbols = Symbols.Of(type.Assembly);
        var method = type.GetMethods(Declared).Cast<MethodBase>().Concat(type.GetConstructors(Declared)).First(m => m.GetMethodBody() is not null);
        return symbols.FileOf(method, 0);
    }

    /// <summary>An instruction: where it is, what it is, its operand, and the offsets a branch of it goes to.</summary>
    private readonly record struct Instruction(int Offset, OpCode Code, long Operand, int[] Jumps);

    /// <summary>A method's instructions, read by the operand size the runtime's own table of opcodes gives.</summary>
    private static List<Instruction> Decode(byte[] il)
    {
        var instructions = new List<Instruction>();
        var at = 0;
        while (at < il.Length)
        {
            var start = at;
            var value = (short)il[at++];
            if (value == 0xFE)
            {
                value = unchecked((short)(0xFE00 | il[at++]));
            }

            var code = Codes[value];
            long operand = 0;
            int[] jumps = [];
            switch (code.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                    operand = (sbyte)il[at];
                    at += 1;
                    jumps = [at + (int)operand];
                    break;
                case OperandType.InlineBrTarget:
                    operand = BitConverter.ToInt32(il, at);
                    at += 4;
                    jumps = [at + (int)operand];
                    break;
                case OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    operand = il[at];
                    at += 1;
                    break;
                case OperandType.InlineVar:
                    operand = BitConverter.ToUInt16(il, at);
                    at += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    operand = BitConverter.ToInt64(il, at);
                    at += 8;
                    break;
                case OperandType.InlineSwitch:
                    var count = BitConverter.ToInt32(il, at);
                    var next = at + 4 + (4 * count);
                    jumps = [.. Enumerable.Range(0, count).Select(branch => next + BitConverter.ToInt32(il, at + 4 + (4 * branch)))];
                    at = next;
                    break;
                default:
                    operand = BitConverter.ToInt32(il, at);
                    at += 4;
                    break;
            }

            instructions.Add(new Instruction(start, code, operand, jumps));
        }

        return instructions;
    }

    /// <summary>An assembly's portable symbols: which source file an instruction was compiled from.</summary>
    private sealed class Symbols : IDisposable
    {
        private readonly PEReader image;
        private readonly MetadataReaderProvider provider;
        private readonly string assembly;

        private Symbols(PEReader image, MetadataReaderProvider provider, string assembly)
        {
            this.image = image;
            this.provider = provider;
            this.assembly = assembly;
        }

        public static Symbols Of(Assembly assembly)
        {
            var image = new PEReader(File.OpenRead(assembly.Location));
            if (!image.TryOpenAssociatedPortablePdb(assembly.Location, path => File.Exists(path) ? File.OpenRead(path) : null, out var provider, out _) || provider is null)
            {
                image.Dispose();
                throw new InvalidOperationException(
                    $"{assembly.GetName().Name} has no portable symbols beside it: the statement check reads which file a statement is written in from them."
                );
            }

            return new Symbols(image, provider, assembly.GetName().Name!);
        }

        /// <summary>The file of the last sequence point at or before <paramref name="offset"/> in the method.</summary>
        public string FileOf(MethodBase method, int offset)
        {
            var reader = provider.GetMetadataReader();
            var handle = MetadataTokens.MethodDefinitionHandle(method.MetadataToken & 0x00FFFFFF);
            DocumentHandle? document = null;
            foreach (var point in reader.GetMethodDebugInformation(handle).GetSequencePoints())
            {
                if (point.Offset > offset)
                {
                    break;
                }

                if (!point.IsHidden)
                {
                    document = point.Document;
                }
            }

            return document is { } found
                ? reader.GetString(reader.GetDocument(found).Name)
                : throw new InvalidOperationException($"{assembly}: {method.DeclaringType?.Name}.{method.Name} has no sequence point at IL_{offset:x4}.");
        }

        public void Dispose()
        {
            provider.Dispose();
            image.Dispose();
        }
    }
}
