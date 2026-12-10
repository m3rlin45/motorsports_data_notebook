using InfernoCloud.Check;

// The reference check, over the programs as published (References.cs):
//   InfernoCloud.Check LIST FOLDER...
// LIST is the committed list of assemblies that may be shipped, one name a line ("#" starts a
// comment). It ends with a code that is not 0 when anything is found.
if (args.Length < 2)
{
    Console.Error.WriteLine("usage: InfernoCloud.Check LIST FOLDER...");
    return 2;
}

var listed = File.ReadLines(args[0])
    .Select(line => line.Split('#')[0].Trim())
    .Where(line => line.Length > 0)
    .ToHashSet(StringComparer.Ordinal);

var found = 0;
foreach (var folder in args[1..])
{
    foreach (var finding in References.Check(folder, listed))
    {
        Console.WriteLine($"REFUSED in {folder}: {finding}");
        found++;
    }
}

Console.WriteLine(found == 0 ? "reference check: clean" : $"reference check: {found} finding(s)");
return found == 0 ? 0 : 1;
