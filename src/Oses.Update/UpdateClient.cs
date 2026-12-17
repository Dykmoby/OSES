using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Oses.Sdk;

namespace Oses.Update;

/// <summary>
/// OTA: checks a package's <c>manifest.json</c> and installs a newer version next to the current one
/// (<c>versions/&lt;v&gt;</c>), then switches <c>current</c>. Errors for the user are short Russian texts.
/// </summary>
public sealed partial class UpdateClient
{
    private static readonly TimeSpan ManifestTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(30);
    private const int MaxManifestBytes = 1024 * 1024;

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();

    private readonly HttpClient _http;
    private readonly string _dataDir;
    private readonly Func<string, bool> _sudoersValid;

    /// <param name="http">Shared client; its <c>Timeout</c> only limits the wait for response headers here.</param>
    /// <param name="sudoersValid">
    /// Checks <c>system/sudoers.d/oses</c> of a new system package before the switch (path → valid). Default:
    /// <see cref="SudoersCheck.IsValid"/> (<c>visudo -cf</c>; without visudo, e.g. on the PC, everything passes).
    /// </param>
    public UpdateClient(HttpClient http, string? dataDir = null, Func<string, bool>? sudoersValid = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _dataDir = dataDir ?? OsesPaths.DataDir;
        _sudoersValid = sudoersValid ?? SudoersCheck.IsValid;
    }

    // ---------------------------------------------------------------- check

    /// <summary>Downloads and validates the manifest. Network and format errors end up in <see cref="UpdateCheck.Error"/>; only cancellation throws.</summary>
    public async Task<UpdateCheck> CheckAsync(InstalledPackage package, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(package.UpdateUrl))
            return new UpdateCheck(package, null, false, "Адрес обновлений не задан");
        if (!Uri.TryCreate(package.UpdateUrl, UriKind.Absolute, out Uri? manifestUri) || !IsHttp(manifestUri))
            return new UpdateCheck(package, null, false, "Некорректный адрес обновлений");

        UpdateManifest? manifest;
        try
        {
            manifest = await FetchManifestAsync(manifestUri, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheck(package, null, false, "Сервер обновлений не отвечает");
        }
        catch (UpdateException ex)
        {
            return new UpdateCheck(package, null, false, ex.Message);
        }
        catch (HttpRequestException)
        {
            return new UpdateCheck(package, null, false, "Нет связи с сервером обновлений");
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UriFormatException)
        {
            return new UpdateCheck(package, null, false, "Некорректный манифест обновлений");
        }

        string? problem = ValidateManifest(manifest, package);
        if (problem != null)
            return new UpdateCheck(package, null, false, problem);

        if (!Uri.TryCreate(manifestUri, manifest.Url, out Uri? packageUri) || !IsHttp(packageUri))
            return new UpdateCheck(package, null, false, "Некорректный адрес пакета в манифесте");
        manifest = manifest with { Url = packageUri.AbsoluteUri };

        bool isNewer = package.CurrentVersion == null || !SemVer.IsValid(package.CurrentVersion) ||
                       SemVer.Compare(manifest.Version, package.CurrentVersion) > 0;
        if (!isNewer)
            return new UpdateCheck(package, manifest, false, null);

        if (!package.IsSystem && !string.IsNullOrWhiteSpace(manifest.MinSystem))
        {
            if (!SemVer.IsValid(manifest.MinSystem))
                return new UpdateCheck(package, null, false, "Некорректный манифест обновлений");
            string? systemVersion = PackageCatalog.LoadSystem(_dataDir)?.CurrentVersion;
            if (systemVersion == null || !SemVer.IsValid(systemVersion) || SemVer.Compare(systemVersion, manifest.MinSystem) < 0)
                return new UpdateCheck(package, manifest, true, $"Нужно сначала обновить систему до {manifest.MinSystem}");
        }

        return new UpdateCheck(package, manifest, true, null);
    }

    private async Task<UpdateManifest> FetchManifestAsync(Uri uri, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ManifestTimeout);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateException(response.StatusCode == HttpStatusCode.NotFound
                ? "Манифест обновлений не найден (404)"
                : $"Сервер обновлений ответил ошибкой {(int)response.StatusCode}");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > MaxManifestBytes)
                throw new UpdateException("Некорректный манифест обновлений");
        }

        UpdateManifest? manifest = JsonSerializer.Deserialize(buffer.ToArray(), UpdateJsonContext.Default.UpdateManifest);
        return manifest ?? throw new UpdateException("Некорректный манифест обновлений");
    }

    private static string? ValidateManifest(UpdateManifest manifest, InstalledPackage package)
    {
        const string bad = "Некорректный манифест обновлений";
        if (string.IsNullOrWhiteSpace(manifest.Id) || string.IsNullOrWhiteSpace(manifest.Url) ||
            string.IsNullOrWhiteSpace(manifest.Version) || string.IsNullOrWhiteSpace(manifest.Sha256))
            return bad;
        if (manifest.Id != package.Id)
            return "Манифест относится к другому пакету";
        if (!SemVer.IsValid(manifest.Version) || !FileTree.IsValidVersionName(manifest.Version))
            return "Некорректная версия в манифесте";
        if (!Sha256Pattern().IsMatch(manifest.Sha256) || manifest.Size <= 0)
            return bad;
        return null;
    }

    private static bool IsHttp(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;

    // -------------------------------------------------------------- install

    /// <summary>
    /// Downloads, verifies, extracts and activates the new version. On any failure the temporary files are removed,
    /// the current version stays untouched and an <see cref="UpdateException"/> with a Russian message is thrown.
    /// Cancellation throws <see cref="OperationCanceledException"/> after cleanup.
    /// </summary>
    public async Task InstallAsync(UpdateCheck check, IProgress<UpdateProgress>? progress = null, CancellationToken ct = default)
    {
        if (check.Error != null)
            throw new UpdateException(check.Error);
        if (check.Manifest == null || !check.IsNewer)
            throw new UpdateException("Нет доступного обновления");

        UpdateManifest manifest = check.Manifest;
        string root = check.Package.Root;
        string versionsDir = Path.Combine(root, PackageSwitcher.VersionsDirName);
        string download = Path.Combine(versionsDir, $".download-{manifest.Version}.tar.gz");
        string partial = Path.Combine(versionsDir, manifest.Version + ".partial");
        string target = Path.Combine(versionsDir, manifest.Version);

        if (!FileTree.IsValidVersionName(manifest.Version) || !Uri.TryCreate(manifest.Url, UriKind.Absolute, out Uri? url) || !IsHttp(url))
            throw new UpdateException("Некорректный манифест обновлений");
        if (FileTree.LinkVersion(Path.Combine(root, PackageSwitcher.CurrentName)) == manifest.Version)
            throw new UpdateException("Эта версия уже установлена");

        try
        {
            Directory.CreateDirectory(versionsDir);
            FileTree.DeleteTree(partial);
            FileTree.DeleteTree(download);

            await DownloadAsync(url, manifest, download, progress, ct).ConfigureAwait(false);

            progress?.Report(new UpdateProgress(UpdateStage.Extracting, 0, 1));
            await Task.Run(() => TarExtractor.Extract(download, partial, progress, ct), ct).ConfigureAwait(false);
            FileTree.DeleteTree(download);
            await Task.Run(() => ValidatePackage(check.Package, manifest, partial), ct).ConfigureAwait(false);

            progress?.Report(new UpdateProgress(UpdateStage.Switching, 0, 1));
            FileTree.DeleteTree(target);
            AtomicFile.Rename(partial, target);
            AtomicFile.FsyncDirectory(versionsDir);
            PackageSwitcher.Activate(root, manifest.Version);
            PackageSwitcher.Prune(root);

            progress?.Report(new UpdateProgress(UpdateStage.Done, 1, 1));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Cleanup(partial, download);
            throw;
        }
        catch (UpdateException)
        {
            Cleanup(partial, download);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException)
        {
            Cleanup(partial, download);
            throw new UpdateException(Describe(ex), ex);
        }
    }

    private async Task DownloadAsync(Uri url, UpdateManifest manifest, string path, IProgress<UpdateProgress>? progress, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new UpdateException($"Сервер не отдал файл обновления (ошибка {(int)response.StatusCode})");
        if (response.Content.Headers.ContentLength is { } declared && declared != manifest.Size)
            throw new UpdateException("Размер файла обновления не совпадает с манифестом");

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = manifest.Size;
        long done = 0;
        var clock = Stopwatch.StartNew();
        long lastReport = -1000;
        progress?.Report(new UpdateProgress(UpdateStage.Downloading, 0, total));

        await using (Stream input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous))
        {
            byte[] buffer = new byte[81920];
            while (true)
            {
                int read;
                using (var stall = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    stall.CancelAfter(StallTimeout);
                    try
                    {
                        read = await input.ReadAsync(buffer, stall.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new UpdateException("Загрузка остановилась: сервер не присылает данные");
                    }
                }
                if (read == 0)
                    break;

                done += read;
                if (done > total)
                    throw new UpdateException("Размер файла обновления не совпадает с манифестом");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                if (progress != null && clock.ElapsedMilliseconds - lastReport >= 100)
                {
                    lastReport = clock.ElapsedMilliseconds;
                    progress.Report(new UpdateProgress(UpdateStage.Downloading, done, total));
                }
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }
        progress?.Report(new UpdateProgress(UpdateStage.Downloading, done, total));

        progress?.Report(new UpdateProgress(UpdateStage.Verifying, 0, 1));
        if (done != total)
            throw new UpdateException("Файл обновления скачан не полностью");
        string actual = Convert.ToHexString(hash.GetHashAndReset());
        if (!actual.Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Контрольная сумма не совпала: файл повреждён при загрузке");
        progress?.Report(new UpdateProgress(UpdateStage.Verifying, 1, 1));
    }

    private void ValidatePackage(InstalledPackage package, UpdateManifest manifest, string dir)
    {
        if (package.IsSystem)
        {
            string versionFile = Path.Combine(dir, "version");
            if (File.Exists(versionFile) && File.ReadAllText(versionFile).Trim() != manifest.Version)
                throw new UpdateException("Версия внутри пакета не совпадает с манифестом");
            // oses-system-apply checks it again before installing; rejecting here keeps such a version from
            // becoming current at all (a broken sudoers file would lock out sudo).
            string sudoers = Path.Combine(dir, SudoersCheck.PackagePath);
            if (File.Exists(sudoers) && !_sudoersValid(sudoers))
                throw new UpdateException("в пакете системы файл sudoers не прошёл проверку visudo");
            return;
        }

        string gameJson = Path.Combine(dir, PackageSwitcher.GameManifestName);
        GameManifest? game;
        try
        {
            game = File.Exists(gameJson)
                ? JsonSerializer.Deserialize(File.ReadAllText(gameJson), UpdateJsonContext.Default.GameManifest)
                : null;
        }
        catch (JsonException)
        {
            game = null;
        }
        if (game == null || game.Id != package.Id || game.Version != manifest.Version || string.IsNullOrWhiteSpace(game.Exec))
            throw new UpdateException("В пакете игры нет корректного game.json");
        if (!File.Exists(Path.Combine(dir, game.Exec)))
            throw new UpdateException("В пакете игры нет исполняемого файла");
    }

    private static void Cleanup(string partial, string download)
    {
        FileTree.DeleteTree(partial);
        FileTree.DeleteTree(download);
    }

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException => "Не удалось скачать обновление: нет связи с сервером",
        OperationCanceledException => "Загрузка прервана по таймауту",
        InvalidDataException => "Файл обновления повреждён",
        IOException io when IsDiskFull(io) => "Недостаточно места на карте памяти",
        _ => "Ошибка записи обновления на карту памяти",
    };

    private static bool IsDiskFull(IOException ex) =>
        ex.HResult is 28 or unchecked((int)0x80070070) or unchecked((int)0x80070027) ||
        ex.Message.Contains("No space left", StringComparison.OrdinalIgnoreCase);
}
