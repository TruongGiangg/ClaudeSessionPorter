using System.IO.Compression;
using System.Text.Json;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Shared.Packaging;

/// <summary>Reads package metadata and entries.</summary>
public static class PackageReader
{
    public const string ManifestEntry = "manifest.json";

    /// <summary>Reads and validates <c>manifest.json</c>. Expected problems surface as <see cref="PorterException"/>.</summary>
    public static async Task<PackageManifest> ReadManifestAsync(string packagePath, CancellationToken cancellationToken)
    {
        if (!File.Exists(packagePath))
        {
            throw new PorterException(CoreText.Format("Package_NotFound", packagePath));
        }

        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            return await ReadManifestAsync(archive, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new PorterException(CoreText.Format("Package_NotValid", packagePath), ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PorterException(CoreText.Format("Package_CannotOpen", packagePath, ex.Message), ex);
        }
    }

    public static async Task<PackageManifest> ReadManifestAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(ManifestEntry)
            ?? throw new PorterException(CoreText.Get("Package_NoManifest"));

        PackageManifest? manifest;
        try
        {
            await using var stream = entry.Open();
            manifest = await JsonSerializer.DeserializeAsync<PackageManifest>(stream, PackageJson.Options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or NotSupportedException)
        {
            throw new PorterException(CoreText.Get("Package_ManifestUnreadable"), ex);
        }

        if (manifest is null)
        {
            throw new PorterException(CoreText.Get("Package_ManifestEmpty"));
        }

        if (manifest.FormatVersion > PackageManifest.CurrentFormatVersion)
        {
            throw new PorterException(
                CoreText.Format("Package_NewerFormat", manifest.FormatVersion, PackageManifest.CurrentFormatVersion));
        }

        return manifest;
    }

    public static async Task<string> Sha256OfEntryAsync(ZipArchive archive, string entryPath, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(PathText.ToEntryPath(entryPath))
            ?? throw new PorterException(CoreText.Format("Package_MissingEntry", entryPath));
        try
        {
            await using var stream = entry.Open();
            return await SharedFileReader.Sha256HexAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new PorterException(CoreText.Format("Package_EntryCorrupt", entryPath), ex);
        }
    }
}
