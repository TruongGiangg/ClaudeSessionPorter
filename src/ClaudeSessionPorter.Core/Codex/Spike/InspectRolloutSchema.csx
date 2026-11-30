using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ZstdSharp;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: InspectRolloutSchema <sessions-directory>");
    return 2;
}

var keyPattern = new Regex(@"^[A-Za-z_][A-Za-z0-9_-]{0,63}$");
var versionPattern = new Regex(@"^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?$");
var drivePathPattern = new Regex(@"^[A-Za-z]:[\\/]");
var fileCounts = new Dictionary<string, int>(StringComparer.Ordinal);
var lineTypes = new Dictionary<string, int>(StringComparer.Ordinal);
var firstLineTypes = new Dictionary<string, int>(StringComparer.Ordinal);
var metadataFields = new Dictionary<string, int>(StringComparer.Ordinal);
var versions = new Dictionary<string, int>(StringComparer.Ordinal);
var pathFields = new Dictionary<string, int>(StringComparer.Ordinal);
int lines = 0, invalidLines = 0, idMatches = 0;
bool roundTripVerified = false;

foreach (var filePath in Directory.EnumerateFiles(args[0], "rollout-*.jsonl*", SearchOption.AllDirectories))
{
    var compressed = filePath.EndsWith(".jsonl.zst", StringComparison.OrdinalIgnoreCase);
    if (!compressed && !filePath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
        continue;

    Count(fileCounts, compressed ? ".jsonl.zst" : ".jsonl");
    using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
    using Stream? decoded = compressed ? new DecompressionStream(file, leaveOpen: true) : null;
    using var reader = new StreamReader(decoded ?? file, new UTF8Encoding(false, true), leaveOpen: true);
    int lineNumber = 0;
    while (reader.ReadLine() is { } line)
    {
        lineNumber++;
        lines++;
        try
        {
            using var json = JsonDocument.Parse(line);
            var root = json.RootElement;
            var type = SafeKey(StringProperty(root, "type"));
            Count(lineTypes, type);
            if (lineNumber == 1)
            {
                Count(firstLineTypes, type);
                if (type == "session_meta" && root.TryGetProperty("payload", out var metadata) &&
                    metadata.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in metadata.EnumerateObject())
                        Count(metadataFields, SafeKey(property.Name));

                    var version = StringProperty(metadata, "cli_version");
                    if (version is not null && versionPattern.IsMatch(version))
                        Count(versions, version);

                    var id = StringProperty(metadata, "id");
                    if (id is not null && Guid.TryParse(id, out _) &&
                        Path.GetFileName(filePath).Contains(id, StringComparison.OrdinalIgnoreCase))
                        idMatches++;
                }
            }
            ScanPaths(root, type);
        }
        catch (JsonException)
        {
            invalidLines++;
        }
    }

    if (compressed && !roundTripVerified && lineNumber > 0)
    {
        using var inputFile = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var input = new DecompressionStream(inputFile);
        using var recompressed = new MemoryStream();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var output = new CompressionStream(recompressed, leaveOpen: true))
        {
            var buffer = new byte[65536];
            for (int read; (read = input.Read(buffer)) != 0;)
            {
                hash.AppendData(buffer, 0, read);
                output.Write(buffer, 0, read);
            }
        }
        var expectedHash = hash.GetHashAndReset();
        recompressed.Position = 0;
        using var roundTrip = new DecompressionStream(recompressed);
        roundTripVerified = SHA256.HashData(roundTrip).SequenceEqual(expectedHash);
        if (!roundTripVerified)
            throw new InvalidDataException("The Zstandard round-trip changed the decoded bytes.");
    }
}

Print("rollouts", fileCounts);
Print("first lines", firstLineTypes);
Print("line types", lineTypes);
Print("session_meta first-line payload keys", metadataFields);
Print("cli versions", versions);
Print("absolute scalar paths by event and field", pathFields);
Console.WriteLine($"lines={lines} invalid={invalidLines} first-line ID matches={idMatches} zstd round-trip={roundTripVerified}");
return invalidLines == 0 && roundTripVerified ? 0 : 1;

void ScanPaths(JsonElement element, string field)
{
    switch (element.ValueKind)
    {
        case JsonValueKind.Object:
            foreach (var property in element.EnumerateObject())
            {
                var kind = PathKind(property.Name);
                if (kind is not null)
                    Count(pathFields, field + ".<path-key> [" + kind + "]");
                ScanPaths(property.Value, field + "." + (kind is null ? SafeKey(property.Name) : "<path-key>"));
            }
            break;
        case JsonValueKind.Array:
            foreach (var item in element.EnumerateArray())
                ScanPaths(item, field + "[]");
            break;
        case JsonValueKind.String:
            var category = PathKind(element.GetString());
            if (category is not null)
                Count(pathFields, field + " [" + category + "]");
            break;
    }
}

string? PathKind(string? value)
{
    if (string.IsNullOrEmpty(value) || value.IndexOfAny(['\r', '\n', '\0']) >= 0)
        return null;
    if (value.StartsWith(@"\\?\", StringComparison.Ordinal))
        return "extended";
    if (value.StartsWith(@"\\", StringComparison.Ordinal))
        return "UNC";
    if (drivePathPattern.IsMatch(value))
        return "drive";
    if (value.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        return "file URI";
    if (value.Length > 1 && value[0] == '/' && !char.IsWhiteSpace(value[1]))
        return "slash-rooted candidate";
    return null;
}

string SafeKey(string? value) =>
    value is not null && keyPattern.IsMatch(value) ? value : "<other>";

static string? StringProperty(JsonElement element, string key) =>
    element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) &&
    value.ValueKind == JsonValueKind.String ? value.GetString() : null;

static void Count(Dictionary<string, int> counts, string key) =>
    counts[key] = counts.GetValueOrDefault(key) + 1;

static void Print(string heading, Dictionary<string, int> values)
{
    Console.WriteLine(heading);
    foreach (var (key, count) in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        Console.WriteLine($"  {key}: {count}");
}
