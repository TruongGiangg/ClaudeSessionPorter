using System.IO.Compression;
using System.Text.Json;
using ClaudeSessionPorter.Core.Shared.Contracts;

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
            throw new PorterException($"Không tìm thấy file package: {packagePath}");
        }

        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            return await ReadManifestAsync(archive, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException ex)
        {
            throw new PorterException($"File không phải package hợp lệ (zip hỏng): {packagePath}", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PorterException($"Không mở được file package {packagePath}: {ex.Message}", ex);
        }
    }

    public static async Task<PackageManifest> ReadManifestAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(ManifestEntry)
            ?? throw new PorterException("Package thiếu manifest.json.");

        PackageManifest? manifest;
        try
        {
            await using var stream = entry.Open();
            manifest = await JsonSerializer.DeserializeAsync<PackageManifest>(stream, PackageJson.Options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or NotSupportedException)
        {
            throw new PorterException("manifest.json không đọc được.", ex);
        }

        if (manifest is null)
        {
            throw new PorterException("manifest.json rỗng.");
        }

        if (manifest.FormatVersion > PackageManifest.CurrentFormatVersion)
        {
            throw new PorterException(
                $"Package dùng format {manifest.FormatVersion}, bản tool này chỉ đọc tới format {PackageManifest.CurrentFormatVersion}. Hãy cập nhật Session Porter.");
        }

        return manifest;
    }

    public static async Task<string> Sha256OfEntryAsync(ZipArchive archive, string entryPath, CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(PathText.ToEntryPath(entryPath))
            ?? throw new PorterException($"Package thiếu file {entryPath}.");
        try
        {
            await using var stream = entry.Open();
            return await SharedFileReader.Sha256HexAsync(stream, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            throw new PorterException($"File {entryPath} trong package bị hỏng.", ex);
        }
    }
}
