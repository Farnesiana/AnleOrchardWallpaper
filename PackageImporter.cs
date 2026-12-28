using System.IO.Compression;

namespace AnleOrchardWallpaper;

internal readonly record struct ImportResult(
    bool Success,
    string EntryHtmlPath,
    string Message,
    bool IsZipImport);

internal static class PackageImporter
{
    private const long MaxTotalExtractedBytes = 512L * 1024 * 1024; // 512 MB safety cap
    private const int MaxEntryCount = 2000;

    public static Task<ImportResult> ImportPathAsync(string filePath)
    {
        return Task.Run(() => ImportPath(filePath));
    }

    public static ImportResult ImportPath(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new ImportResult(false, string.Empty, "所选文件不存在，请重新选择。", false);
        }

        string fullPath = Path.GetFullPath(filePath);
        string ext = Path.GetExtension(fullPath);

        if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return ImportZip(fullPath);
        }

        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".htm", StringComparison.OrdinalIgnoreCase))
        {
            return new ImportResult(true, fullPath, "已选择本地离线 HTML 文件。", false);
        }

        return new ImportResult(
            false,
            string.Empty,
            "仅支持导入 .zip 压缩包或 .html 离线网页文件。",
            false);
    }

    public static void CleanupOldImportedSites(string? activeHtmlPath)
    {
        try
        {
            string sitesRoot = HostConfig.ImportedSitesDirectory;
            if (!Directory.Exists(sitesRoot)) return;

            string? activeFull = string.IsNullOrWhiteSpace(activeHtmlPath)
                ? null
                : Path.GetFullPath(activeHtmlPath);

            foreach (string dir in Directory.EnumerateDirectories(sitesRoot))
            {
                string dirFull = Path.GetFullPath(dir);
                if (!dirFull.EndsWith(Path.DirectorySeparatorChar))
                    dirFull += Path.DirectorySeparatorChar;

                if (activeFull is not null &&
                    activeFull.StartsWith(dirFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                    // Ignore directories still locked by WebView2; they will be cleaned on next launch.
                }
            }
        }
        catch
        {
            // Non-fatal cleanup.
        }
    }

    private static ImportResult ImportZip(string zipPath)
    {
        string stagingDir = Path.Combine(
            HostConfig.ImportedSitesDirectory,
            $"staging_{Guid.NewGuid():N}");

        try
        {
            Directory.CreateDirectory(HostConfig.ImportedSitesDirectory);

            using var archive = ZipFile.OpenRead(zipPath);
            var validEntries = archive.Entries
                .Where(e => !IsIgnoredMetadataEntry(e.FullName))
                .ToList();

            if (validEntries.Count == 0)
            {
                return new ImportResult(false, string.Empty, "压缩包为空，请确认文件完整。", true);
            }

            if (validEntries.Count > MaxEntryCount)
            {
                return new ImportResult(false, string.Empty, "压缩包内文件数量异常过多，已取消导入。", true);
            }

            // Locate playable entry inside the archive.
            if (!TryLocatePlayableTarget(validEntries, out string rootPrefix, out string entryRelPath, out bool isFolderBuild))
            {
                if (LooksLikeSourceOnlyRepo(validEntries))
                {
                    return new ImportResult(
                        false,
                        string.Empty,
                        "检测到这是纯程序源码包（anle-orchard-source），不含角色、场景图和声音素材，无法直接启动。\r\n\r\n" +
                        "请前往成品网页仓库 anle-orchard/anle-orchard.github.io 点击绿色 Code → Download ZIP 下载后再导入，或直接导入本地构建好的 蜜桃安.html / dist\\index.html。",
                        true);
                }

                return new ImportResult(
                    false,
                    string.Empty,
                    "未在压缩包中找到可运行的安乐果园离线网页（需要包含 index.html + assets/ 目录，或单文件 蜜桃安.html）。",
                    true);
            }

            Directory.CreateDirectory(stagingDir);
            string stagingFull = Path.GetFullPath(stagingDir);
            if (!stagingFull.EndsWith(Path.DirectorySeparatorChar))
                stagingFull += Path.DirectorySeparatorChar;

            long totalExtracted = 0;

            foreach (ZipArchiveEntry entry in validEntries)
            {
                string norm = NormalizeZipPath(entry.FullName);
                if (string.IsNullOrEmpty(norm) || norm.EndsWith('/')) continue;

                string relInside;
                if (isFolderBuild)
                {
                    if (!string.IsNullOrEmpty(rootPrefix))
                    {
                        if (!norm.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                        relInside = norm.Substring(rootPrefix.Length);
                    }
                    else
                    {
                        relInside = norm;
                    }
                }
                else
                {
                    if (!norm.Equals(entryRelPath, StringComparison.OrdinalIgnoreCase)) continue;
                    relInside = Path.GetFileName(norm);
                }

                if (string.IsNullOrEmpty(relInside)) continue;

                string destPath = Path.GetFullPath(Path.Combine(stagingDir, relInside.Replace('/', Path.DirectorySeparatorChar)));
                // Strict Zip Slip guard.
                if (!destPath.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase))
                {
                    return new ImportResult(false, string.Empty, "压缩包包含非法路径，已中止导入。", true);
                }

                totalExtracted += entry.Length;
                if (totalExtracted > MaxTotalExtractedBytes)
                {
                    return new ImportResult(false, string.Empty, "压缩包解压体积超过安全上限（512 MB），已中止导入。", true);
                }

                string? destParent = Path.GetDirectoryName(destPath);
                if (!string.IsNullOrEmpty(destParent))
                    Directory.CreateDirectory(destParent);

                using Stream inStream = entry.Open();
                using FileStream outStream = new(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
                CopyWithLimit(inStream, outStream, MaxTotalExtractedBytes - (totalExtracted - entry.Length));
            }

            string targetEntryName = isFolderBuild
                ? entryRelPath.Substring(rootPrefix.Length).Replace('/', Path.DirectorySeparatorChar)
                : Path.GetFileName(entryRelPath);

            string stagedEntryHtml = Path.Combine(stagingDir, targetEntryName);
            if (!File.Exists(stagedEntryHtml))
            {
                return new ImportResult(false, string.Empty, "解压后未找到入口网页文件，请重试。", true);
            }

            if (isFolderBuild)
            {
                string assetsDir = Path.Combine(stagingDir, "assets");
                bool hasAssetsJs = Directory.Exists(assetsDir) &&
                    Directory.EnumerateFiles(assetsDir, "*.js").Any();
                if (!hasAssetsJs)
                {
                    return new ImportResult(false, string.Empty, "压缩包缺少 assets/*.js 运行脚本，无法启动。", true);
                }
            }

            string finalDir = Path.Combine(
                HostConfig.ImportedSitesDirectory,
                $"pkg_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}");

            Directory.Move(stagingDir, finalDir);
            string finalEntryHtml = Path.Combine(finalDir, targetEntryName);

            return new ImportResult(
                true,
                finalEntryHtml,
                isFolderBuild ? "已成功导入并解压网页版资源包。" : "已成功导入离线单文件网页。",
                true);
        }
        catch (InvalidDataException)
        {
            return new ImportResult(false, string.Empty, "压缩包已损坏或不是有效的 ZIP 文件，请重新下载。", true);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, string.Empty, $"导入压缩包失败：{ex.Message}", true);
        }
        finally
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }
        }
    }

    private static bool TryLocatePlayableTarget(
        List<ZipArchiveEntry> entries,
        out string rootPrefix,
        out string entryRelPath,
        out bool isFolderBuild)
    {
        rootPrefix = string.Empty;
        entryRelPath = string.Empty;
        isFolderBuild = false;

        var filePaths = entries
            .Select(e => (Entry: e, Path: NormalizeZipPath(e.FullName)))
            .Where(x => !string.IsNullOrEmpty(x.Path) && !x.Path.EndsWith('/'))
            .ToList();

        // Priority 1: Folder build (index.html with sibling assets/*.js, preferring shallowest path).
        var indexCandidates = filePaths
            .Where(x => Path.GetFileName(x.Path).Equals("index.html", StringComparison.OrdinalIgnoreCase))
            .OrderBy(x => x.Path.Count(c => c == '/'))
            .ToList();

        foreach (var cand in indexCandidates)
        {
            string prefix = GetDirectoryPrefix(cand.Path);
            string assetsPrefix = prefix + "assets/";
            bool hasAssetsJs = filePaths.Any(f =>
                f.Path.StartsWith(assetsPrefix, StringComparison.OrdinalIgnoreCase) &&
                f.Path.EndsWith(".js", StringComparison.OrdinalIgnoreCase));

            if (hasAssetsJs)
            {
                rootPrefix = prefix;
                entryRelPath = cand.Path;
                isFolderBuild = true;
                return true;
            }
        }

        // Priority 2: Standalone single-file offline HTML (e.g. 蜜桃安.html or large self-contained HTML outside src/ & tools/).
        var standaloneCandidates = filePaths
            .Where(x =>
            {
                string name = Path.GetFileName(x.Path);
                if (!name.EndsWith(".html", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                    return false;

                if (name.Equals("蜜桃安.html", StringComparison.OrdinalIgnoreCase))
                    return true;

                // Ignore template / dev files from source repo.
                string lower = "/" + x.Path.ToLowerInvariant();
                if (lower.Contains("/src/") || lower.Contains("/tools/") || name.Equals("behavior.html", StringComparison.OrdinalIgnoreCase))
                    return false;

                // Standalone offline HTML embeds assets and is typically many megabytes.
                return x.Entry.Length >= 512 * 1024;
            })
            .OrderByDescending(x => Path.GetFileName(x.Path).Equals("蜜桃安.html", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(x => x.Entry.Length)
            .ToList();

        if (standaloneCandidates.Count > 0)
        {
            var chosen = standaloneCandidates[0];
            rootPrefix = GetDirectoryPrefix(chosen.Path);
            entryRelPath = chosen.Path;
            isFolderBuild = false;
            return true;
        }

        return false;
    }

    private static bool LooksLikeSourceOnlyRepo(List<ZipArchiveEntry> entries)
    {
        bool hasPackageJson = false;
        bool hasSrcJs = false;
        foreach (var e in entries)
        {
            string norm = "/" + NormalizeZipPath(e.FullName).ToLowerInvariant();
            if (norm.EndsWith("/package.json")) hasPackageJson = true;
            if (norm.Contains("/src/") && norm.EndsWith(".js")) hasSrcJs = true;
            if (hasPackageJson && hasSrcJs) return true;
        }
        return false;
    }

    private static bool IsIgnoredMetadataEntry(string fullName)
    {
        string norm = NormalizeZipPath(fullName);
        return norm.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) ||
               norm.EndsWith("/.DS_Store", StringComparison.OrdinalIgnoreCase) ||
               norm.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeZipPath(string fullName)
    {
        return fullName.Replace('\\', '/').TrimStart('/');
    }

    private static string GetDirectoryPrefix(string normalizedPath)
    {
        int idx = normalizedPath.LastIndexOf('/');
        return idx >= 0 ? normalizedPath.Substring(0, idx + 1) : string.Empty;
    }

    private static void CopyWithLimit(Stream source, Stream destination, long maxBytes)
    {
        byte[] buffer = new byte[81920];
        long written = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > maxBytes)
            {
                throw new InvalidOperationException("解压数据超过安全体积限制。");
            }
            destination.Write(buffer, 0, read);
        }
    }
}
