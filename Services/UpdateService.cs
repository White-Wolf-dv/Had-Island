using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HadIsland.Models;

namespace HadIsland.Services;

public sealed class UpdateService : IDisposable
{
    public const string DefaultTargetBranch = "updates";

    private const string ReleasesApiUrl =
        "https://api.github.com/repos/White-Wolf-dv/Had-Island/releases?per_page=15";

    private static readonly string UpdateCacheRoot =
        Path.Combine(Path.GetTempPath(), "HadIsland_Update");

    private static readonly string UpdateDoneMarkerPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HadIsland",
        "update_done.json");

    private readonly HttpClient _http;
    private CancellationTokenSource? _downloadCts;

    private sealed class UpdateMarkerPayload
    {
        public long ReleaseId { get; set; }
        public string VersionTag { get; set; } = string.Empty;
        public string AssetStamp { get; set; } = string.Empty;
        public string AppDir { get; set; } = string.Empty;
    }

    public Version CurrentVersion { get; }
    public string CurrentVersionLabel => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";
    public UpdateInfo? AvailableUpdate { get; private set; }
    public bool IsDownloading { get; private set; }

    public UpdateService()
    {
        CurrentVersion = DetectAssemblyVersion();

        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"HadIsland/{CurrentVersion}");
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    private static string CurrentAppDir =>
        AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// Finalizes any completed update marker (saving installed release metadata to settings.json)
    /// and removes all temporary download/staging/script cache files so zero extra space is used.
    /// </summary>
    public void FinalizePendingUpdateAndCleanupCache(SettingsService settingsService)
    {
        try
        {
            if (File.Exists(UpdateDoneMarkerPath))
            {
                string json = File.ReadAllText(UpdateDoneMarkerPath, Encoding.UTF8);
                var marker = JsonSerializer.Deserialize<UpdateMarkerPayload>(json);
                if (marker is not null && marker.ReleaseId > 0)
                {
                    var s = settingsService.Current;
                    s.InstalledReleaseId = marker.ReleaseId;
                    s.InstalledReleaseTag = marker.VersionTag;
                    s.InstalledAssetStamp = marker.AssetStamp;
                    s.InstalledAppDir = marker.AppDir;
                    s.SkippedUpdateVersion = string.Empty;
                    settingsService.Save();
                }

                try { File.Delete(UpdateDoneMarkerPath); } catch { }
            }

            // Clean up legacy marker file if left over from an older patch
            string legacyMarker = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "HadIsland",
                ".update_done");
            if (File.Exists(legacyMarker))
            {
                try { File.Delete(legacyMarker); } catch { }
            }
        }
        catch { }

        // Retry cache cleanup in the background in case apply_update.cmd is still exiting
        _ = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 8; attempt++)
            {
                CleanupTempCache();
                if (!Directory.Exists(UpdateCacheRoot))
                    break;
                await Task.Delay(450);
            }
        });
    }

    public static void CleanupTempCache()
    {
        try
        {
            if (Directory.Exists(UpdateCacheRoot))
                Directory.Delete(UpdateCacheRoot, recursive: true);
        }
        catch
        {
            // Delete individual unlocked files/subfolders if cmd.exe still holds the script briefly
            try
            {
                if (Directory.Exists(UpdateCacheRoot))
                {
                    foreach (string dir in Directory.GetDirectories(UpdateCacheRoot))
                    {
                        try { Directory.Delete(dir, recursive: true); } catch { }
                    }
                    foreach (string file in Directory.GetFiles(UpdateCacheRoot))
                    {
                        try { File.Delete(file); } catch { }
                    }
                    try { Directory.Delete(UpdateCacheRoot, recursive: false); } catch { }
                }
            }
            catch { }
        }

        // Remove any stray write-permission probe files in the app folder
        try
        {
            foreach (string tmp in Directory.GetFiles(CurrentAppDir, ".hadisland_write_*.tmp"))
            {
                try { File.Delete(tmp); } catch { }
            }
        }
        catch { }
    }

    public Version GetEffectiveCurrentVersion(AppSettings settings)
    {
        Version effective = CurrentVersion;

        if (IsSameAppDirectory(settings.InstalledAppDir) &&
            TryParseReleaseVersion(settings.InstalledReleaseTag, out var installedTagVer) &&
            installedTagVer > effective)
        {
            effective = installedTagVer;
        }

        return effective;
    }

    public string GetEffectiveVersionLabel(AppSettings settings)
    {
        var v = GetEffectiveCurrentVersion(settings);
        return $"v{v.Major}.{v.Minor}.{v.Build}";
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(AppSettings settings, CancellationToken ct = default)
    {
        string branch = string.IsNullOrWhiteSpace(settings.UpdateBranch)
            ? DefaultTargetBranch
            : settings.UpdateBranch.Trim();

        Version effectiveVersion = GetEffectiveCurrentVersion(settings);
        string effectiveLabel = $"v{effectiveVersion.Major}.{effectiveVersion.Minor}.{effectiveVersion.Build}";
        bool sameDir = IsSameAppDirectory(settings.InstalledAppDir);

        try
        {
            using var resp = await _http.GetAsync(ReleasesApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Error,
                    Message = $"GitHub returned {(int)resp.StatusCode}"
                };
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Error,
                    Message = "Invalid GitHub response"
                };
            }

            UpdateInfo? bestUpdate = null;
            bool foundNewerWithoutZip = false;

            foreach (var root in doc.RootElement.EnumerateArray())
            {
                if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean())
                    continue;

                // Only accept releases targeting the configured branch
                string releaseBranch = root.TryGetProperty("target_commitish", out var tc)
                    ? (tc.GetString() ?? "")
                    : "";
                if (!string.Equals(releaseBranch, branch, StringComparison.OrdinalIgnoreCase))
                    continue;

                long releaseId = root.TryGetProperty("id", out var idProp) && idProp.TryGetInt64(out long parsedId)
                    ? parsedId
                    : 0;

                string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
                if (!TryParseReleaseVersion(tag, out var remoteVersion))
                    continue;

                // Skip if this version is not newer than what is currently installed
                if (remoteVersion <= effectiveVersion)
                    continue;

                if (bestUpdate is not null && remoteVersion <= bestUpdate.ParsedVersion)
                    continue;

                string htmlUrl = root.TryGetProperty("html_url", out var h) ? (h.GetString() ?? "") : "";
                string body = root.TryGetProperty("body", out var b) ? (b.GetString() ?? "") : "";

                string downloadUrl = string.Empty;
                string assetName = string.Empty;
                string assetStamp = string.Empty;
                long assetSize = 0;

                if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
                {
                    foreach (var asset in assets.EnumerateArray())
                    {
                        string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "") : "";
                        if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;

                        downloadUrl = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "") : "";
                        assetName = name;
                        assetSize = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;

                        long assetId = asset.TryGetProperty("id", out var aid) && aid.TryGetInt64(out long parsedAid)
                            ? parsedAid
                            : 0;
                        string updatedAt = asset.TryGetProperty("updated_at", out var ua) ? (ua.GetString() ?? "") : "";
                        assetStamp = $"{assetId}:{updatedAt}";

                        // Prefer win-x64 or portable zip if multiple zip assets exist
                        if (name.Contains("win-x64", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("portable", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                }

                if (string.IsNullOrWhiteSpace(downloadUrl))
                {
                    foundNewerWithoutZip = true;
                    continue;
                }

                // Double protection: skip if this exact GitHub release & asset were already installed here
                if (sameDir &&
                    releaseId > 0 &&
                    releaseId == settings.InstalledReleaseId &&
                    (string.IsNullOrEmpty(settings.InstalledAssetStamp) ||
                     string.Equals(assetStamp, settings.InstalledAssetStamp, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                string cleanTag = tag.StartsWith('v') || tag.StartsWith('V')
                    ? tag
                    : $"v{remoteVersion.Major}.{remoteVersion.Minor}.{remoteVersion.Build}";

                bestUpdate = new UpdateInfo
                {
                    ReleaseId = releaseId,
                    VersionTag = cleanTag,
                    ParsedVersion = remoteVersion,
                    ReleaseNotes = ExtractShortSummary(body),
                    DownloadUrl = downloadUrl,
                    ReleasePageUrl = htmlUrl,
                    AssetFileName = assetName,
                    AssetStamp = assetStamp,
                    AssetSizeBytes = assetSize
                };
            }

            if (bestUpdate is not null)
            {
                AvailableUpdate = bestUpdate;
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.UpdateAvailable,
                    Update = bestUpdate,
                    Message = $"{bestUpdate.VersionTag} available ({branch})"
                };
            }

            AvailableUpdate = null;
            if (foundNewerWithoutZip)
            {
                return new UpdateCheckResult
                {
                    Status = UpdateCheckStatus.Error,
                    Message = $"Release on '{branch}' has no .zip attached"
                };
            }

            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.UpToDate,
                Message = $"Up to date ({effectiveLabel} • {branch})"
            };
        }
        catch
        {
            return new UpdateCheckResult
            {
                Status = UpdateCheckStatus.Error,
                Message = "Could not reach GitHub"
            };
        }
    }

    /// <summary>
    /// Downloads the release ZIP, extracts it to a clean staging directory,
    /// validates HadIsland.exe, immediately deletes the ZIP, and returns the staged root path.
    /// Cleans up all temporary files if cancelled or failed.
    /// </summary>
    public async Task<string?> DownloadAndStageUpdateAsync(
        UpdateInfo info,
        IProgress<(double Ratio, bool Extracting)>? progress = null)
    {
        if (IsDownloading || string.IsNullOrWhiteSpace(info.DownloadUrl))
            return null;

        IsDownloading = true;
        _downloadCts = new CancellationTokenSource();

        string zipPath = Path.Combine(UpdateCacheRoot, info.AssetFileName);
        string stagingDir = Path.Combine(UpdateCacheRoot, "staging");

        try
        {
            // Start from a completely clean cache directory
            CleanupTempCache();
            Directory.CreateDirectory(UpdateCacheRoot);

            using var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd($"HadIsland/{CurrentVersion}");

            using var resp = await downloadClient.GetAsync(
                info.DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                _downloadCts.Token);

            resp.EnsureSuccessStatusCode();

            long totalBytes = resp.Content.Headers.ContentLength ?? info.AssetSizeBytes;
            await using (var src = await resp.Content.ReadAsStreamAsync(_downloadCts.Token))
            await using (var dst = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            {
                byte[] buffer = new byte[81920];
                long totalRead = 0;
                int read;

                while ((read = await src.ReadAsync(buffer, _downloadCts.Token)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), _downloadCts.Token);
                    totalRead += read;

                    if (totalBytes > 0)
                    {
                        double ratio = Math.Clamp((double)totalRead / totalBytes, 0.0, 1.0) * 0.90;
                        progress?.Report((ratio, false));
                    }
                }

                await dst.FlushAsync(_downloadCts.Token);
            }

            progress?.Report((0.92, true));

            string resolvedSourceDir = await Task.Run(() =>
            {
                ZipFile.ExtractToDirectory(zipPath, stagingDir, overwriteFiles: true);

                // Unwrap single nested folder if the ZIP was packed with a top-level directory
                string[] topFiles = Directory.GetFiles(stagingDir);
                string[] topDirs = Directory.GetDirectories(stagingDir);
                if (topFiles.Length == 0 && topDirs.Length == 1)
                    return topDirs[0];

                return stagingDir;
            }, _downloadCts.Token);

            // Delete the downloaded ZIP immediately to free disk space right away
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }

            // Safety validation: ensure the extracted package actually contains HadIsland.exe
            string stagedExe = Path.Combine(resolvedSourceDir, "HadIsland.exe");
            if (!File.Exists(stagedExe))
            {
                CleanupTempCache();
                return null;
            }

            progress?.Report((1.0, true));
            return resolvedSourceDir;
        }
        catch
        {
            CleanupTempCache();
            return null;
        }
        finally
        {
            IsDownloading = false;
            _downloadCts?.Dispose();
            _downloadCts = null;
        }
    }

    public void CancelDownload()
    {
        try { _downloadCts?.Cancel(); } catch { }
    }

    /// <summary>
    /// Writes a JSON completion marker in temp, spawns a tiny hidden updater script that waits for
    /// HadIsland to exit, replaces all application files via robocopy, copies the completion marker
    /// on success (zero shell-escaping issues), deletes all temp cache files, and relaunches HadIsland.
    /// </summary>
    public static bool ApplyStagedUpdateAndRestart(string stagedSourceDir, UpdateInfo info)
    {
        if (string.IsNullOrWhiteSpace(stagedSourceDir) || !Directory.Exists(stagedSourceDir))
            return false;

        try
        {
            string appDir = CurrentAppDir;
            string exePath = Environment.ProcessPath ?? Path.Combine(appDir, "HadIsland.exe");
            string scriptPath = Path.Combine(UpdateCacheRoot, "apply_update.cmd");
            string pendingMarkerPath = Path.Combine(UpdateCacheRoot, "pending_update.json");
            int currentPid = Environment.ProcessId;

            string? markerDir = Path.GetDirectoryName(UpdateDoneMarkerPath);
            if (!string.IsNullOrWhiteSpace(markerDir))
                Directory.CreateDirectory(markerDir);

            // Write clean UTF-8 JSON directly from C# so cmd.exe never parses special characters like '|' or '&'
            var payload = new UpdateMarkerPayload
            {
                ReleaseId = info.ReleaseId,
                VersionTag = info.VersionTag,
                AssetStamp = info.AssetStamp,
                AppDir = appDir
            };
            File.WriteAllText(
                pendingMarkerPath,
                JsonSerializer.Serialize(payload),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            bool needsElevation = !HasDirectoryWriteAccess(appDir);

            // If elevated, relaunch through explorer.exe so HadIsland runs non-elevated (keeps Drag & Drop working)
            string relaunchCmd = needsElevation
                ? $"start \"\" explorer.exe \"{exePath}\""
                : $"start \"\" \"{exePath}\"";

            string script = $"""
                @echo off
                chcp 65001 >nul
                setlocal

                set "PID={currentPid}"
                set "SRC={stagedSourceDir}"
                set "DST={appDir}"
                set "TEMP_ROOT={UpdateCacheRoot}"
                set "PENDING_MARKER={pendingMarkerPath}"
                set "DONE_MARKER={UpdateDoneMarkerPath}"

                :: Wait up to 20 seconds for HadIsland.exe to release all file locks
                set /a tries=0
                :wait_loop
                tasklist /FI "PID eq %PID%" 2>nul | find "%PID%" >nul
                if errorlevel 1 goto do_copy
                set /a tries+=1
                if %tries% GEQ 20 (
                    taskkill /PID %PID% /F >nul 2>&1
                    ping -n 2 127.0.0.1 >nul
                    goto do_copy
                )
                ping -n 2 127.0.0.1 >nul
                goto wait_loop

                :do_copy
                robocopy "%SRC%" "%DST%" /E /IS /IT /R:5 /W:1 /NP /NFL /NDL /NJH /NJS >nul
                set "RC=%ERRORLEVEL%"

                :: Record installed release only if robocopy succeeded (exit codes 0..7)
                if %RC% LSS 8 (
                    copy /Y "%PENDING_MARKER%" "%DONE_MARKER%" >nul 2>&1
                )

                :: Clean up staged files, archives, and pending marker immediately
                cd /d "%TEMP%"
                rmdir /S /Q "%TEMP_ROOT%\staging" >nul 2>&1
                del /F /Q "%TEMP_ROOT%\*.zip" >nul 2>&1
                del /F /Q "%PENDING_MARKER%" >nul 2>&1

                :: Relaunch updated HadIsland
                {relaunchCmd}

                :: Self-delete script and remove empty cache folder (app startup also enforces full cleanup)
                ping -n 2 127.0.0.1 >nul
                (goto) 2>nul & del /F /Q "%~f0" >nul 2>&1 & rmdir /Q "%TEMP_ROOT%" >nul 2>&1
                """;

            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = !needsElevation,
                UseShellExecute = needsElevation,
                Verb = needsElevation ? "runas" : string.Empty
            };

            Process.Start(psi);
            return true;
        }
        catch
        {
            CleanupTempCache();
            return false;
        }
    }

    private static bool IsSameAppDirectory(string? savedAppDir)
    {
        if (string.IsNullOrWhiteSpace(savedAppDir)) return false;
        string normalizedSaved = savedAppDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return string.Equals(CurrentAppDir, normalizedSaved, StringComparison.OrdinalIgnoreCase);
    }

    private static Version DetectAssemblyVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        Version best = NormalizeVersion(asm.GetName().Version ?? new Version(1, 0, 5, 0));

        var fileVerAttr = asm.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
        if (!string.IsNullOrWhiteSpace(fileVerAttr) && TryParseReleaseVersion(fileVerAttr, out var fv) && fv > best)
            best = fv;

        var infoVerAttr = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVerAttr))
        {
            int plus = infoVerAttr.IndexOf('+');
            string cleanInfo = plus > 0 ? infoVerAttr[..plus] : infoVerAttr;
            if (TryParseReleaseVersion(cleanInfo, out var iv) && iv > best)
                best = iv;
        }

        return best;
    }

    private static bool HasDirectoryWriteAccess(string directoryPath)
    {
        try
        {
            string probeFile = Path.Combine(directoryPath, $".hadisland_write_{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probeFile, "ok");
            File.Delete(probeFile);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryParseReleaseVersion(string rawTag, out Version version)
    {
        version = new Version(0, 0, 0, 0);
        if (string.IsNullOrWhiteSpace(rawTag)) return false;

        string cleaned = rawTag.Trim().TrimStart('v', 'V');
        int dash = cleaned.IndexOf('-');
        if (dash > 0) cleaned = cleaned[..dash];
        int plus = cleaned.IndexOf('+');
        if (plus > 0) cleaned = cleaned[..plus];

        if (!Version.TryParse(cleaned, out var parsed) || parsed is null)
            return false;

        version = NormalizeVersion(parsed);
        return true;
    }

    private static Version NormalizeVersion(Version v) =>
        new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static string ExtractShortSummary(string markdownBody)
    {
        if (string.IsNullOrWhiteSpace(markdownBody))
            return "New features, smoother animations & fixes";

        foreach (string line in markdownBody.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmed = line.Trim().TrimStart('#', '-', '*', ' ');
            if (trimmed.Length >= 8)
                return trimmed.Length > 70 ? trimmed[..70] + "..." : trimmed;
        }
        return "New version is ready to install";
    }

    public void Dispose()
    {
        CancelDownload();
        _http.Dispose();
    }
}
