using System.Buffers.Binary;
using System.Security.Cryptography;
using Neo.IO.Data.LevelDB;

if (args.Length != 2)
{
    Console.Error.WriteLine("Usage: compare <baseline LevelDB directory> <variant LevelDB directory>");
    return 2;
}

foreach (string path in args)
{
    if (!File.Exists(Path.Combine(path, "CURRENT")))
    {
        Console.Error.WriteLine($"Not a completed LevelDB directory: {path}");
        return 2;
    }
}

using var options = new Options { CreateIfMissing = false };
using var baseline = DB.Open(args[0], options);
using var variant = DB.Open(args[1], options);
using var baselineEntries = baseline.GetEnumerator();
using var variantEntries = variant.GetEnumerator();
using var baselineHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
using var variantHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
long count = 0;
long differences = 0;
while (true)
{
    bool hasBaseline = baselineEntries.MoveNext();
    bool hasVariant = variantEntries.MoveNext();
    if (!hasBaseline && !hasVariant) break;
    if (hasBaseline) Append(baselineHash, baselineEntries.Current);
    if (hasVariant) Append(variantHash, variantEntries.Current);
    if (!hasBaseline || !hasVariant ||
        !baselineEntries.Current.Key.AsSpan().SequenceEqual(variantEntries.Current.Key) ||
        !baselineEntries.Current.Value.AsSpan().SequenceEqual(variantEntries.Current.Value))
    {
        differences++;
        if (differences <= 20)
            Console.WriteLine($"Difference at entry {count}: baseline={KeyOrNone(hasBaseline, baselineEntries.Current)} variant={KeyOrNone(hasVariant, variantEntries.Current)}");
    }
    count++;
    if (count % 1_000_000 == 0) Console.WriteLine($"Compared {count:N0} entries, {differences:N0} differences");
}
Console.WriteLine($"Entries compared: {count:N0}");
Console.WriteLine($"Differences: {differences:N0}");
Console.WriteLine($"Baseline SHA-256: {Convert.ToHexString(baselineHash.GetHashAndReset())}");
Console.WriteLine($"Variant SHA-256: {Convert.ToHexString(variantHash.GetHashAndReset())}");
return differences == 0 ? 0 : 1;

static string KeyOrNone(bool present, KeyValuePair<byte[], byte[]> entry) =>
    present ? Convert.ToHexString(entry.Key) : "<none>";

static void Append(IncrementalHash hash, KeyValuePair<byte[], byte[]> entry)
{
    Span<byte> length = stackalloc byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(length, entry.Key.Length);
    hash.AppendData(length);
    hash.AppendData(entry.Key);
    BinaryPrimitives.WriteInt32LittleEndian(length, entry.Value.Length);
    hash.AppendData(length);
    hash.AppendData(entry.Value);
}
