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
    long AssetSize);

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

    public static async Task<AppUpdate?> CheckForUpdateAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));

        using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();

        await using var responseStream = await response.Content.ReadAsStreamAsync(timeout.Token);
        var release = await JsonSerializer.DeserializeAsync<GitHubReleaseResponse>(
            responseStream,
            cancellationToken: timeout.Token);

        if (release is null || !TryParseVersionTag(release.TagName, out var releaseVersion))
            throw new InvalidDataException("GitHub вернул некорректную версию релиза.");
        var tagName = release.TagName!;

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

        return new AppUpdate(releaseVersion, tagName, downloadUri.AbsoluteUri, digest, asset.Size);
    }

    public static async Task<string> DownloadAndVerifyAsync(AppUpdate update, CancellationToken cancellationToken)
    {
        var downloadPath = Path.Combine(Path.GetTempPath(), $"TrayCharge-update-{Guid.NewGuid():N}.exe");

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(15));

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

    public static void StartReplacement(string downloadedFile)
    {
        var executablePath = GetCurrentExecutablePath();
        var scriptPath = Path.Combine(Path.GetTempPath(), $"TrayCharge-update-{Guid.NewGuid():N}.ps1");
        var script = BuildReplacementScript(
            Process.GetCurrentProcess().Id,
            downloadedFile,
            executablePath,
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

    private static bool TryParseVersionTag(string? tagName, out Version version)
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

    private static bool TryParseSha256(string? value, out string digest)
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
        string scriptPath,
        string releasePageUrl)
    {
        return $$"""
            $ErrorActionPreference = 'Stop'
            $appProcessId = {{processId}}
            $downloadPath = {{ToPowerShellLiteral(downloadedFile)}}
            $targetPath = {{ToPowerShellLiteral(executablePath)}}
            $scriptPath = {{ToPowerShellLiteral(scriptPath)}}
            $releasePageUrl = {{ToPowerShellLiteral(releasePageUrl)}}
            $stagedPath = "$targetPath.update"

            try {
                Wait-Process -Id $appProcessId -ErrorAction SilentlyContinue
                Copy-Item -LiteralPath $downloadPath -Destination $stagedPath -Force -ErrorAction Stop
                Move-Item -LiteralPath $stagedPath -Destination $targetPath -Force -ErrorAction Stop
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
