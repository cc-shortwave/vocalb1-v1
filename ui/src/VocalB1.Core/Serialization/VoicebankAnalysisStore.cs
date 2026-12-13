using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using VocalB1.Core.Models;

namespace VocalB1.Core.Serialization;

/// <summary>
/// Persists voicebank decompositions inside the bank itself, under a dedicated cache folder, so an
/// unchanged bank travels with its measurements and is decomposed once. Each entry is named by the
/// bank's fingerprint (SHA-256 of every wav's relative path, size and write time): adding, removing or
/// replacing samples yields a different file name, so a stale entry can never be picked up.
/// </summary>
public static class VoicebankAnalysisStore
{
    private const string FormatName = "vocalb1.voicebank-cache";
    private const int FormatVersion = 1;

    /// <summary>Folder created inside the bank; the leading dot keeps it out of the way in explorers.</summary>
    public const string FolderName = ".vocalb1-cache";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    // Banks touched during this session, so "clear cache" can also wipe banks that are no longer bound.
    private static readonly ConcurrentDictionary<string, byte> SeenRoots =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Cache folder inside one bank, or null when the bank path is unusable.</summary>
    public static string? CacheDirectoryFor(string? voicebankRoot)
    {
        var key = VoicebankAnalysisCache.NormalizeRoot(voicebankRoot);
        if (key.Length == 0 || !Directory.Exists(key))
            return null;

        SeenRoots[key] = 0;
        return Path.Combine(key, FolderName);
    }

    /// <summary>Cache file for the bank's current contents, or null when it has no samples.</summary>
    public static string? FilePathFor(string? voicebankRoot)
    {
        var folder = CacheDirectoryFor(voicebankRoot);
        if (folder is null)
            return null;

        var fingerprint = Fingerprint(voicebankRoot);
        return fingerprint.Length == 0 ? null : Path.Combine(folder, fingerprint + ".json");
    }

    /// <summary>
    /// SHA-256 over the sorted relative paths, sizes and write times of every wav in the bank. Computed
    /// on demand (bank contents may change while the app runs) and empty for a directory without samples.
    /// </summary>
    public static string Fingerprint(string? voicebankRoot)
    {
        var root = VoicebankAnalysisCache.NormalizeRoot(voicebankRoot);
        return root.Length == 0 ? string.Empty : ComputeFingerprint(root);
    }

    private static string ComputeFingerprint(string root)
    {
        if (!Directory.Exists(root))
            return string.Empty;

        List<string> files;
        try
        {
            files = [.. Directory.EnumerateFiles(root, "*.wav", SearchOption.AllDirectories)];
        }
        catch (Exception)
        {
            return string.Empty;
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        if (files.Count == 0)
            return string.Empty;

        var builder = new StringBuilder();
        foreach (var file in files)
        {
            long length;
            DateTime? modified;
            try
            {
                var info = new FileInfo(file);
                length = info.Length;
                modified = info.LastWriteTimeUtc;
            }
            catch (Exception)
            {
                return string.Empty;
            }

            builder.Append(Path.GetRelativePath(root, file)).Append('|')
                .Append(length).Append('|')
                .Append(modified?.Ticks ?? 0).Append('\n');
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Loads the saved decomposition matching the bank's current contents. Returns false when nothing is
    /// saved, the file is malformed, or the bank changed since it was measured.
    /// </summary>
    public static bool TryLoad(string? voicebankRoot, [NotNullWhen(true)] out VoicebankAnalysis? analysis)
    {
        analysis = null;

        var path = FilePathFor(voicebankRoot);
        if (path is null || !File.Exists(path))
            return false;

        try
        {
            var entry = JsonSerializer.Deserialize<CacheEntry>(File.ReadAllText(path), JsonOptions);
            if (entry is null
                || entry.Analysis is null
                || !string.Equals(entry.Format, FormatName, StringComparison.Ordinal)
                || entry.Version != FormatVersion
                || !string.Equals(entry.Fingerprint, Path.GetFileNameWithoutExtension(path),
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var loaded = entry.Analysis;
            loaded.Source = "cache";
            loaded.GeneratedAt = entry.SavedAt;
            Rebind(loaded);
            analysis = loaded;
            return true;
        }
        catch (Exception)
        {
            // A corrupt cache must never block startup: the caller falls back to a fresh analysis.
            return false;
        }
    }

    /// <summary>
    /// Writes the decomposition next to the bank and drops entries of superseded contents. Returns false
    /// when the bank has no samples or the folder is not writable (for example a read-only install).
    /// </summary>
    public static bool Save(string? voicebankRoot, VoicebankAnalysis analysis)
    {
        var path = FilePathFor(voicebankRoot);
        if (path is null)
            return false;

        try
        {
            var entry = new CacheEntry
            {
                Format = FormatName,
                Version = FormatVersion,
                VoicebankRoot = VoicebankAnalysisCache.NormalizeRoot(voicebankRoot),
                Fingerprint = Path.GetFileNameWithoutExtension(path),
                SavedAt = DateTimeOffset.Now,
                Analysis = analysis,
            };
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(entry, JsonOptions));

            // The new fingerprint names the only valid entry; earlier measurements are stale.
            foreach (var stale in Directory.EnumerateFiles(
                         Path.GetDirectoryName(path)!, "*.json"))
            {
                if (string.Equals(stale, path, StringComparison.OrdinalIgnoreCase))
                    continue;
                try { File.Delete(stale); } catch (Exception) { /* best effort */ }
            }

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Removes every saved decomposition of one bank (best effort).</summary>
    public static void Delete(string? voicebankRoot)
    {
        var folder = CacheDirectoryFor(voicebankRoot);
        if (folder is null || !Directory.Exists(folder))
            return;

        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
            {
                try { File.Delete(file); } catch (Exception) { /* best effort */ }
            }
        }
        catch (Exception)
        {
            // An unreadable cache folder is not worth failing the user's clear action.
        }
    }

    /// <summary>Removes every saved decomposition of every bank touched in this session.</summary>
    public static void Clear()
    {
        foreach (var root in SeenRoots.Keys)
            Delete(root);
        SeenRoots.Clear();
    }

    /// <summary>Restores case-insensitive lookups and drops malformed numbers after deserialization.</summary>
    private static void Rebind(VoicebankAnalysis analysis)
    {
        analysis.Phonemes = new Dictionary<string, PhonemeMeasurement>(
            analysis.Phonemes ?? [], StringComparer.OrdinalIgnoreCase);
        analysis.Vowels = new Dictionary<string, double[]>(
            analysis.Vowels ?? [], StringComparer.OrdinalIgnoreCase);
        analysis.Breath = new Dictionary<string, double>(
            analysis.Breath ?? [], StringComparer.OrdinalIgnoreCase);
        analysis.Failed ??= [];

        foreach (var (key, value) in analysis.Phonemes.ToList())
        {
            if (value is null || value.Formants is null || value.Formants.Length < 7
                || value.Formants.Any(v => !double.IsFinite(v) || v <= 0))
            {
                analysis.Phonemes.Remove(key);
            }
        }

        foreach (var (key, value) in analysis.Vowels.ToList())
        {
            if (value is null || value.Length < 7
                || value.Any(v => !double.IsFinite(v) || v <= 0))
            {
                analysis.Vowels.Remove(key);
            }
        }

        foreach (var (key, value) in analysis.Breath.ToList())
        {
            if (!double.IsFinite(value) || value <= 0)
                analysis.Breath.Remove(key);
        }
    }

    private sealed class CacheEntry
    {
        public string? Format { get; set; }

        public int Version { get; set; }

        public string? VoicebankRoot { get; set; }

        public string? Fingerprint { get; set; }

        public DateTimeOffset SavedAt { get; set; }

        public VoicebankAnalysis? Analysis { get; set; }
    }
}
