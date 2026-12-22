using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Windows.Threading;
using Vigilo.Core.Platform;

namespace Vigilo.App;

/// <summary>
/// Checks GitHub Releases for a newer version and, when the user clicks "Güncelle", downloads the installer,
/// verifies its SHA-256 checksum against SHA256SUMS.txt, and launches a silent upgrade.
/// HttpClient is created only during a check/download and disposed immediately so zero idle sockets remain in memory.
/// </summary>
internal sealed class AppUpdater(
    Dispatcher dispatcher,
    Func<AppSettings> getSettings,
    Action<AppSettings> saveSettings,
    Action<string, string, bool> notify,
    Action requestShutdown)
{
    private const int MaxRedirects = 5;
    private const long MaxInstallerBytes = 250L * 1024 * 1024;
    private const long MaxChecksumsBytes = 64L * 1024;
    private const int ErrorCancelled = 1223;

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(5);

    private bool _busy;
    private UpdateInfo? _available;
    private string? _status;

    public UpdateInfo? Available => _available;

    public bool Busy => _busy;

    public string? StatusText => _status;

    public event Action? StateChanged;

    public static Version CurrentVersion =>
        UpdateCheck.Normalize(Assembly.GetExecutingAssembly().GetName().Version);

    /// <summary>Removes leftover installer files from previous updates (safe to call at startup).</summary>
    public static void CleanupStaging()
    {
        foreach (string dir in StagingDirectories())
        {
            try
            {
                if (!Directory.Exists(dir))
                {
                    continue;
                }

                foreach (string file in Directory.EnumerateFiles(dir, "Vigilo-*-kurulum.exe"))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>Runs a version check in the background. Safe to call from the UI thread.</summary>
    public void StartCheck(bool manual, bool fullScreen, bool inQuietHours)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        if (manual)
        {
            _status = "Güncellemeler kontrol ediliyor…";
        }

        RaiseChanged();
        var current = CurrentVersion;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            UpdateInfo? found = null;
            bool failed = false;
            try
            {
                found = FetchLatestAsync(current).GetAwaiter().GetResult();
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
                failed = true;
            }

            dispatcher.BeginInvoke(() =>
            {
                _busy = false;
                if (failed)
                {
                    if (manual)
                    {
                        _status = "Güncelleme kontrolü başarısız (internet bağlantısını kontrol et).";
                    }

                    RaiseChanged();
                    return;
                }

                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var settings = getSettings();
                var updatedSettings = settings with { LastUpdateCheckUnix = now };
                _available = found;

                if (found is null)
                {
                    _status = manual ? "Vigilo güncel." : null;
                    saveSettings(updatedSettings);
                    RaiseChanged();
                    return;
                }

                _status = "Güncelleme mevcut: " + found.Tag;
                bool shouldNotify = !manual
                    && !string.Equals(settings.LastNotifiedVersion, found.Tag, StringComparison.OrdinalIgnoreCase)
                    && !fullScreen
                    && !inQuietHours;
                if (shouldNotify)
                {
                    updatedSettings = updatedSettings with { LastNotifiedVersion = found.Tag };
                }

                saveSettings(updatedSettings);
                RaiseChanged();

                if (shouldNotify)
                {
                    notify(
                        "Vigilo güncellemesi mevcut (" + found.Tag + ")",
                        "Paneli açıp 'Güncelle' butonuna tıklayarak otomatik güncelleyebilirsin.",
                        false);
                }
            });
        });
    }

    /// <summary>Downloads, verifies SHA-256, and starts silent installation of the available update.</summary>
    public void StartInstall()
    {
        if (_busy || _available is not { } info)
        {
            return;
        }

        _busy = true;
        _status = "Güncelleme hazırlanıyor…";
        RaiseChanged();

        ThreadPool.QueueUserWorkItem(_ =>
        {
            string? installerPath = null;
            try
            {
                ReportStatus("Doğrulama dosyası indiriliyor…");
                string checksums = DownloadStringAsync(
                    info.ChecksumsUrl,
                    MaxChecksumsBytes,
                    "Bu sürümde doğrulama dosyası (SHA256SUMS.txt) bulunamadı.").GetAwaiter().GetResult();
                string? expectedHash = UpdateCheck.FindExpectedHash(checksums, info.InstallerFileName);
                if (expectedHash is null)
                {
                    throw new InvalidOperationException("Bu sürümde SHA256SUMS.txt doğrulama kaydı bulunamadı.");
                }

                string stagingDir = PrepareStagingDirectory();
                installerPath = Path.Combine(stagingDir, info.InstallerFileName);
                string actualHash = DownloadFileAndHashAsync(
                    info.InstallerUrl,
                    installerPath,
                    "Bu sürümün kurulum dosyası henüz yayınlanmamış.",
                    pct => ReportStatus("İndiriliyor %" + pct.ToString(CultureInfo.InvariantCulture) + "…")).GetAwaiter().GetResult();

                ReportStatus("Dosya doğrulanıyor…");
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(installerPath);
                    throw new InvalidOperationException("İndirilen dosyanın SHA-256 doğrulaması eşleşmedi.");
                }

                ReportStatus("Güncelleme başlatılıyor…");
                if (!LaunchInstaller(installerPath))
                {
                    // User cancelled the UAC prompt.
                    TryDelete(installerPath);
                    FinishInstallError("Güncelleme iptal edildi.");
                    return;
                }

                dispatcher.BeginInvoke(() =>
                {
                    _busy = false;
                    _status = "Güncelleme kuruluyor…";
                    RaiseChanged();
                    requestShutdown();
                });
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                if (installerPath is not null)
                {
                    TryDelete(installerPath);
                }

                string message = ex switch
                {
                    InvalidOperationException => ex.Message,
                    TaskCanceledException => "İndirme zaman aşımına uğradı; internet bağlantını kontrol edip tekrar dene.",
                    HttpRequestException => "İnternet bağlantısı kurulamadı; biraz sonra tekrar dene.",
                    _ => "Güncelleme başlatılamadı: " + ex.Message,
                };
                FinishInstallError(message);
            }
        });
    }

    private void ReportStatus(string text) =>
        dispatcher.BeginInvoke(() =>
        {
            _status = text;
            RaiseChanged();
        });

    private void FinishInstallError(string message) =>
        dispatcher.BeginInvoke(() =>
        {
            _busy = false;
            _status = message;
            RaiseChanged();
            notify("Vigilo güncellemesi", message, true);
        });

    private void RaiseChanged() => StateChanged?.Invoke();

    private static async Task<UpdateInfo?> FetchLatestAsync(Version currentVersion)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = CreateClient(handler, CheckTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Head, UpdateCheck.LatestReleaseUri());
        using var response = await client.SendAsync(request).ConfigureAwait(false);
        string? location = response.Headers.Location?.ToString();
        return UpdateCheck.BuildIfNewer(currentVersion, location);
    }

    private static async Task<string> DownloadStringAsync(Uri url, long maxBytes, string notFoundMessage)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = CreateClient(handler, CheckTimeout);
        using var response = await SendFollowingAllowedRedirectsAsync(client, url, notFoundMessage).ConfigureAwait(false);
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var memory = new MemoryStream();
        await CopyBoundedAsync(stream, memory, maxBytes, null, null).ConfigureAwait(false);
        return System.Text.Encoding.UTF8.GetString(memory.ToArray());
    }

    private static async Task<string> DownloadFileAndHashAsync(Uri url, string destinationPath, string notFoundMessage, Action<int> onPercent)
    {
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = CreateClient(handler, DownloadTimeout);
        using var response = await SendFollowingAllowedRedirectsAsync(client, url, notFoundMessage).ConfigureAwait(false);
        long? contentLength = response.Content.Headers.ContentLength;
        if (contentLength is > MaxInstallerBytes)
        {
            throw new InvalidOperationException("Kurulum dosyası beklenenden büyük.");
        }

        using var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using (var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await CopyBoundedAsync(input, output, MaxInstallerBytes, contentLength, onPercent, hasher).ConfigureAwait(false);
        }

        return Convert.ToHexStringLower(hasher.GetCurrentHash());
    }

    private static async Task<HttpResponseMessage> SendFollowingAllowedRedirectsAsync(HttpClient client, Uri startUrl, string notFoundMessage)
    {
        Uri current = startUrl;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!UpdateCheck.IsAllowedDownloadUri(current))
            {
                throw new InvalidOperationException("İzin verilmeyen indirme adresi: " + current.Host);
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            int code = (int)response.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } next)
            {
                current = next.IsAbsoluteUri ? next : new Uri(current, next);
                response.Dispose();
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                if (code == 404)
                {
                    throw new InvalidOperationException(notFoundMessage);
                }

                if (code is 403 or 429)
                {
                    throw new InvalidOperationException("GitHub indirme sınırı doldu; biraz sonra tekrar dene.");
                }

                if (code >= 500)
                {
                    throw new InvalidOperationException("GitHub sunucusuna şu an ulaşılamıyor; biraz sonra tekrar dene.");
                }

                throw new InvalidOperationException("İndirme sunucusu beklenmeyen yanıt verdi (" + code.ToString(CultureInfo.InvariantCulture) + ").");
            }

            return response;
        }

        throw new InvalidOperationException("Çok fazla yönlendirme.");
    }

    private static async Task CopyBoundedAsync(
        Stream input,
        Stream output,
        long maxBytes,
        long? expectedLength,
        Action<int>? onPercent,
        IncrementalHash? hasher = null)
    {
        byte[] buffer = new byte[65536];
        long total = 0;
        int lastPercent = -1;
        while (true)
        {
            int read = await input.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > maxBytes)
            {
                throw new InvalidOperationException("İndirme boyut sınırı aşıldı.");
            }

            hasher?.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);

            if (onPercent is not null && expectedLength is > 0)
            {
                int pct = (int)Math.Clamp(total * 100 / expectedLength.Value, 0, 100);
                if (pct != lastPercent)
                {
                    lastPercent = pct;
                    onPercent(pct);
                }
            }
        }
    }

    private static HttpClient CreateClient(HttpClientHandler handler, TimeSpan timeout)
    {
        var client = new HttpClient(handler, disposeHandler: false) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Vigilo/" + CurrentVersion);
        return client;
    }

    /// <summary>
    /// Elevated processes must not execute installers from user-writable %TEMP%. When elevated, uses a dedicated
    /// admin-only folder under %ProgramData%\Vigilo\updates.
    /// </summary>
    private static string PrepareStagingDirectory()
    {
        if (Autostart.IsElevated())
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vigilo", "updates");
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            Directory.CreateDirectory(dir);
            new DirectoryInfo(dir).SetAccessControl(security);
            return dir;
        }

        string userDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigilo", "updates");
        Directory.CreateDirectory(userDir);
        return userDir;
    }

    private static string[] StagingDirectories() =>
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Vigilo", "updates"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigilo", "updates"),
    ];

    private static bool LaunchInstaller(string installerPath)
    {
        const string silentArgs = "/SILENT /CLOSEAPPLICATIONS /NORESTART";
        var info = Autostart.IsElevated()
            ? new ProcessStartInfo(installerPath)
            {
                Arguments = silentArgs,
                UseShellExecute = false,
            }
            : new ProcessStartInfo(installerPath)
            {
                Arguments = silentArgs,
                UseShellExecute = true,
                Verb = "runas",
            };
        try
        {
            using var _ = Process.Start(info);
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
