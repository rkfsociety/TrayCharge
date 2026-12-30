using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BluetoothBatteryTray;

internal sealed record AppUpdate(
    Version Version,
    string TagName,
    string DownloadUrl,
    string Sha256Digest,
    long AssetSize,
    bool UseGitHubCli);

internal static class ApplicationUpdater
{
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/rkfsociety/TrayCharge/releases/latest";
    private const string LatestReleasePageUrl = "https://github.com/rkfsociety/TrayCharge/releases/latest";
    private const string AssetName = "TrayCharge.exe";
    private const long MaximumAssetSize = 512L * 1024 * 1024;
    private static readonly HttpClient httpClient = CreateHttpClient();

    public static Version CurrentVersion
    {
        get
        {
            var version = Assembly.GetEntryAssembly()?.GetName().Version
                ?? throw new InvalidOperationException("Не удалось определить версию TrayCharge.");
            return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
        }
    }

    public static async Task<AppUpdate?> CheckForUpdateAsync(
        CancellationToken cancellationToken,
        IReadOnlyCollection<string>? blockedVersions = null)
    {
        var (release, useGitHubCli) = await GetLatestReleaseWithRetryAsync(cancellationToken);

        if (release is null || !TryParseVersionTag(release.TagName, out var releaseVersion))
            throw new InvalidDataException("GitHub вернул некорректную версию релиза.");
        var tagName = release.TagName!;

        if (blockedVersions is not null
            && blockedVersions.Any(text => Version.TryParse(text, out var blocked) && blocked == releaseVersion))
        {
            // A release known to be broken (rolled back on this machine). Skip it
            // silently; the next fixed release carries a higher version number.
            return null;
        }

        if (releaseVersion <= CurrentVersion)
            return null;

        var asset = release.Assets?.SingleOrDefault(candidate => candidate.Name == AssetName)
            ?? throw new InvalidDataException($"В релизе {release.TagName} нет файла {AssetName}.");

        if (asset.Size <= 0 || asset.Size > MaximumAssetSize)
            throw new InvalidDataException("Размер файла обновления недопустим.");

        if (!TryParseSha256(asset.Digest, out var digest))
            throw new InvalidDataException("GitHub не предоставил контрольную сумму SHA-256 обновления.");

        if (!Uri.TryCreate(asset.BrowserDownloadUrl, UriKind.Absolute, out var downloadUri)
            || downloadUri.Scheme != Uri.UriSchemeHttps
            || !downloadUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || downloadUri.AbsolutePath != $"/rkfsociety/TrayCharge/releases/download/{tagName}/{AssetName}"
            || !string.IsNullOrEmpty(downloadUri.Query))
        {
            throw new InvalidDataException("GitHub вернул недопустимую ссылку на файл обновления.");
        }

        return new AppUpdate(releaseVersion, tagName, downloadUri.AbsoluteUri, digest, asset.Size, useGitHubCli);
    }

    private static async Task<(GitHubReleaseResponse Release, bool UseGitHubCli)> GetLatestReleaseWithRetryAsync(
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                return await GetLatestReleaseAsync(timeout.Token);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                if (attempt >= 1)
                    throw new TimeoutException("GitHub не ответил вовремя после двух попыток.", ex);
            }
            catch (HttpRequestException ex) when (attempt < 1 &&
                (ex.StatusCode is null || (int)ex.StatusCode.Value >= 500 ||
                 (int)ex.StatusCode.Value == 429))
            {
                Debug.WriteLine($"GitHub request failed: {ex.Message}");
            }
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
    }

    private static async Task<(GitHubReleaseResponse Release, bool UseGitHubCli)> GetLatestReleaseAsync(
        CancellationToken cancellationToken)
    {
        string? cliError = null;
        GitHubCliResult? cliResult = null;
        try
        {
            cliResult = await TryRunGitHubCliAsync(
                ["api", "repos/rkfsociety/TrayCharge/releases/latest"],
                TimeSpan.FromSeconds(15),
                cancellationToken);
        }
        catch (TimeoutException exception)
        {
            cliError = exception.Message;
        }

        if (cliResult is { ExitCode: 0 })
            return (DeserializeGitHubRelease(cliResult.StandardOutput), true);

        if (cliResult is not null)
            cliError = string.IsNullOrWhiteSpace(cliResult.StandardError)
                ? $"GitHub CLI завершился с кодом {cliResult.ExitCode}."
                : cliResult.StandardError.Trim();

        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            var cliDetails = string.IsNullOrWhiteSpace(cliError)
                ? "GitHub CLI не найден или не авторизован."
                : $"GitHub CLI: {cliError}";
            throw new InvalidOperationException(
                $"GitHub вернул 404. Репозиторий может быть приватным. Для приватного релиза установите GitHub CLI, выполните `gh auth login` под аккаунтом с доступом и повторите проверку. {cliDetails}");
        }

        response.EnsureSuccessStatusCode();
        await using var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var release = await JsonSerializer.DeserializeAsync<GitHubReleaseResponse>(
            responseStream,
            cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("GitHub вернул пустой ответ о релизе.");

        return (release, false);
    }

    private static GitHubReleaseResponse DeserializeGitHubRelease(string json) =>
        JsonSerializer.Deserialize<GitHubReleaseResponse>(json)
        ?? throw new InvalidDataException("GitHub CLI вернул пустой ответ о релизе.");

    private static async Task<GitHubCliResult?> TryRunGitHubCliAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "gh",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        Process process;
        try
        {
            process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Не удалось запустить GitHub CLI.");
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode is 2 or 3)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        using (process)
        using (var commandTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            commandTimeout.CancelAfter(timeout);
            var standardOutputTask = process.StandardOutput.ReadToEndAsync();
            var standardErrorTask = process.StandardError.ReadToEndAsync();

            try
            {
                await process.WaitForExitAsync(commandTimeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (InvalidOperationException) when (process.HasExited)
                    {
                        Debug.WriteLine("GitHub CLI exited while cancellation was being applied.");
                    }
                }

                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(standardOutputTask, standardErrorTask);
                if (cancellationToken.IsCancellationRequested)
                    throw;

                throw new TimeoutException($"GitHub CLI не ответил за {timeout.TotalSeconds:0} секунд.");
            }

            await Task.WhenAll(standardOutputTask, standardErrorTask);
            return new GitHubCliResult(
                process.ExitCode,
                standardOutputTask.Result,
                standardErrorTask.Result);
        }
    }

    public static async Task<string> DownloadAndVerifyAsync(AppUpdate update, CancellationToken cancellationToken)
    {
        var downloadPath = Path.Combine(Path.GetTempPath(), $"TrayCharge-update-{Guid.NewGuid():N}.exe");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));

            if (update.UseGitHubCli)
            {
                var result = await TryRunGitHubCliAsync(
                    [
                        "release", "download", update.TagName,
                        "--repo", "rkfsociety/TrayCharge",
                        "--pattern", AssetName,
                        "--output", downloadPath
                    ],
                    TimeSpan.FromMinutes(15),
                    timeout.Token);

                if (result is null)
                    throw new InvalidOperationException("GitHub CLI исчез во время загрузки обновления.");
                if (result.ExitCode != 0)
                {
                    var cliError = string.IsNullOrWhiteSpace(result.StandardError)
                        ? $"Код выхода: {result.ExitCode}"
                        : result.StandardError.Trim();
                    throw new InvalidOperationException(
                        $"GitHub CLI не смог скачать приватный релиз. Проверьте, что `gh auth status` показывает аккаунт с доступом к репозиторию. {cliError}");
                }

                await VerifyDownloadedFileAsync(downloadPath, update, timeout.Token);
                VerifyDownloadedFileVersion(downloadPath, update);
                return downloadPath;
            }

            using var response = await httpClient.GetAsync(
                update.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            response.EnsureSuccessStatusCode();

            var finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is null || finalUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidDataException("Загрузка обновления не завершилась по защищённому HTTPS-соединению.");

            if (response.Content.Headers.ContentLength is long contentLength && contentLength != update.AssetSize)
                throw new InvalidDataException("Размер скачанного файла не совпадает с размером релизного файла.");

            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var destination = new FileStream(
                downloadPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81_920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            var buffer = new byte[81_920];
            long totalBytes = 0;
            int bytesRead;
            while ((bytesRead = await source.ReadAsync(buffer.AsMemory(), timeout.Token)) > 0)
            {
                totalBytes += bytesRead;
                if (totalBytes > update.AssetSize || totalBytes > MaximumAssetSize)
                    throw new InvalidDataException("Скачанный файл превышает допустимый размер.");

                hash.AppendData(buffer, 0, bytesRead);
                await destination.WriteAsync(buffer.AsMemory(0, bytesRead), timeout.Token);
            }

            if (totalBytes != update.AssetSize)
                throw new InvalidDataException("Скачанный файл имеет неполный размер.");

            var actualDigest = Convert.ToHexString(hash.GetHashAndReset());
            if (!actualDigest.Equals(update.Sha256Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма скачанного файла не совпала с релизом GitHub.");

            await destination.FlushAsync(timeout.Token);
            VerifyDownloadedFileVersion(downloadPath, update);
            return downloadPath;
        }
        catch (Exception downloadException)
        {
            var cleanupError = TryDeleteFile(downloadPath);
            if (cleanupError is not null)
                throw new AggregateException("Не удалось удалить временный файл после сбоя загрузки.", downloadException, cleanupError);

            throw;
        }
    }

    private static async Task VerifyDownloadedFileAsync(
        string downloadPath,
        AppUpdate update,
        CancellationToken cancellationToken)
    {
        var file = new FileInfo(downloadPath);
        if (!file.Exists || file.Length != update.AssetSize || file.Length > MaximumAssetSize)
            throw new InvalidDataException("Размер файла, скачанного через GitHub CLI, не совпадает с релизом.");

        await using var stream = new FileStream(
            downloadPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81_920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var actualDigest = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
        if (!actualDigest.Equals(update.Sha256Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма файла, скачанного через GitHub CLI, не совпала с релизом.");
    }

    private static void VerifyDownloadedFileVersion(string downloadPath, AppUpdate update)
    {
        var info = FileVersionInfo.GetVersionInfo(downloadPath);
        if (info.FileMajorPart != update.Version.Major
            || info.FileMinorPart != update.Version.Minor
            || info.FileBuildPart != update.Version.Build)
        {
            throw new InvalidDataException(
                $"Версия скачанного файла ({info.FileVersion ?? "неизвестна"}) не совпадает с версией релиза {update.TagName}.");
        }
    }

    public static void StartReplacement(string downloadedFile)
    {
        var executablePath = GetCurrentExecutablePath();
        var scriptPath = Path.Combine(Path.GetTempPath(), $"TrayCharge-update-{Guid.NewGuid():N}.ps1");
        var executableDirectory = Path.GetDirectoryName(executablePath)
            ?? throw new InvalidOperationException("Не удалось определить папку TrayCharge для обновления.");
        var stagedPath = Path.Combine(executableDirectory, $"TrayCharge-{Guid.NewGuid():N}.update");
        var script = BuildReplacementScript(
            Process.GetCurrentProcess().Id,
            downloadedFile,
            executablePath,
            stagedPath,
            Path.Combine(executableDirectory, UpdateRecovery.BackupFileName),
            scriptPath,
            LatestReleasePageUrl);

        try
        {
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            var powershellPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");
            if (!File.Exists(powershellPath))
                throw new FileNotFoundException("Не найден Windows PowerShell для завершения обновления.", powershellPath);

            var startInfo = new ProcessStartInfo
            {
                FileName = powershellPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-ExecutionPolicy");
            startInfo.ArgumentList.Add("Bypass");
            startInfo.ArgumentList.Add("-File");
            startInfo.ArgumentList.Add(scriptPath);

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Не удалось запустить помощник обновления.");
        }
        catch (Exception startException)
        {
            var cleanupError = TryDeleteFile(scriptPath);
            if (cleanupError is not null)
                throw new AggregateException("Не удалось запустить обновление и удалить временный скрипт.", startException, cleanupError);

            throw;
        }
    }

    public static Exception? DeleteDownloadedFile(string path) => TryDeleteFile(path);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("TrayCharge");
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        return client;
    }

    internal static bool TryParseVersionTag(string? tagName, out Version version)
    {
        if (tagName is not null
            && tagName.StartsWith('v')
            && Version.TryParse(tagName[1..], out var parsed)
            && parsed.Build >= 0
            && parsed.Revision < 0)
        {
            version = parsed;
            return true;
        }

        version = new Version(0, 0, 0);
        return false;
    }

    internal static bool TryParseSha256(string? value, out string digest)
    {
        digest = string.Empty;
        if (value is null || !value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
            return false;

        var hex = value[7..];
        if (hex.Length != 64 || hex.Any(character => !Uri.IsHexDigit(character)))
            return false;

        digest = hex;
        return true;
    }

    private static string GetCurrentExecutablePath()
    {
        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
            throw new InvalidOperationException("Не удалось определить файл программы для обновления.");

        var entryAssemblyPath = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrWhiteSpace(entryAssemblyPath)
            && !Path.GetFileNameWithoutExtension(entryAssemblyPath)
                .Equals(Path.GetFileNameWithoutExtension(executablePath), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Автообновление работает только для запущенного файла TrayCharge.exe.");
        }

        return Path.GetFullPath(executablePath);
    }

    private static string BuildReplacementScript(
        int processId,
        string downloadedFile,
        string executablePath,
        string stagedPath,
        string backupPath,
        string scriptPath,
        string releasePageUrl)
    {
        return $$"""
            $ErrorActionPreference = 'Stop'
            $appProcessId = {{processId}}
            $downloadPath = {{ToPowerShellLiteral(downloadedFile)}}
            $targetPath = {{ToPowerShellLiteral(executablePath)}}
            $stagedPath = {{ToPowerShellLiteral(stagedPath)}}
            $backupPath = {{ToPowerShellLiteral(backupPath)}}
            $scriptPath = {{ToPowerShellLiteral(scriptPath)}}
            $releasePageUrl = {{ToPowerShellLiteral(releasePageUrl)}}

            try {
                Wait-Process -Id $appProcessId -ErrorAction SilentlyContinue
                Copy-Item -LiteralPath $downloadPath -Destination $stagedPath -Force -ErrorAction Stop
                if (Test-Path -LiteralPath $targetPath) {
                    Copy-Item -LiteralPath $targetPath -Destination $backupPath -Force -ErrorAction Stop
                    Move-Item -LiteralPath $stagedPath -Destination $targetPath -Force -ErrorAction Stop
                }
                else {
                    Move-Item -LiteralPath $stagedPath -Destination $targetPath -ErrorAction Stop
                }
                Start-Process -FilePath $targetPath -ErrorAction Stop | Out-Null
            }
            catch {
                $installError = $_.Exception.Message
                $restartError = $null
                if (Test-Path -LiteralPath $targetPath) {
                    try {
                        Start-Process -FilePath $targetPath -ErrorAction Stop | Out-Null
                    }
                    catch {
                        $restartError = $_.Exception.Message
                        if (Test-Path -LiteralPath $backupPath) {
                            try {
                                Copy-Item -LiteralPath $backupPath -Destination $targetPath -Force -ErrorAction Stop
                                Start-Process -FilePath $targetPath -ErrorAction Stop | Out-Null
                                $restartError = $null
                            }
                            catch {
                                $restartError += "`r`nНе удалось восстановить предыдущую версию: " + $_.Exception.Message
                            }
                        }
                    }
                }

                Add-Type -AssemblyName System.Windows.Forms
                $message = "Не удалось завершить обновление автоматически. Скачайте новую версию вручную: " + $releasePageUrl + "`r`n`r`n" + $installError
                if ($restartError) {
                    $message += "`r`n`r`nНе удалось перезапустить приложение: " + $restartError
                }
                [System.Windows.Forms.MessageBox]::Show($message, 'TrayCharge') | Out-Null
            }
            finally {
                Remove-Item -LiteralPath $downloadPath -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $stagedPath -Force -ErrorAction SilentlyContinue
                Remove-Item -LiteralPath $scriptPath -Force -ErrorAction SilentlyContinue
            }
            """;
    }

    private static string ToPowerShellLiteral(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

    private static Exception? TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return exception;
        }
    }

    private sealed record GitHubCliResult(int ExitCode, string StandardOutput, string StandardError);

    private sealed class GitHubReleaseResponse
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubReleaseAsset>? Assets { get; set; }
    }

    private sealed class GitHubReleaseAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string? BrowserDownloadUrl { get; set; }

        [JsonPropertyName("digest")]
        public string? Digest { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }
    }
}
