// src/Renamer/Services/LocalAiService.cs
// C# 12 / WPF .NET 8 / Windows x64 / Renamer.exe

using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using Renamer.Models;

namespace Renamer.Services;

public sealed record AiMediaClassification(string Slug, string? TargetFolder);

public sealed partial class LocalAiService : IDisposable
{
    public const string LlamaCppVulkanZipUrl = AiModelCatalog.LlamaCppVulkanZipUrl;

    public static IReadOnlyList<AiModelPreset> Presets => AiModelCatalog.Presets;

    private static readonly string[] FillerPrefixes =
    [
        "voici ", "une photo de ", "photo de ", "image de ", "une image de ",
        "photographie de ", "capture de ", "video de ", "une video de "
    ];

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "le", "la", "les", "l", "un", "une", "des", "du", "de", "d",
        "en", "au", "aux", "sur", "dans", "avec", "et", "a", "pour", "par",
        "qui", "est", "sont", "photo", "image", "video", "capture", "vue"
    };

    private readonly HttpClient _inferenceClient = new(new HttpClientHandler { UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(120)
    };
    private readonly HttpClient _downloadClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly NamingService _naming = new();
    private readonly ShellThumbnailService _thumbnails = new();

    private Process? _serverProcess;
    private SafeFileHandle? _jobHandle;
    private int _activePort;
    private string? _loadedPresetId;
    private bool _disposed;

    public bool IsServerRunning => _serverProcess is { HasExited: false } && _activePort > 0;

    public static string SidecarAiDirectory
    {
        get
        {
            string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrEmpty(exeDir))
                return Path.Combine(exeDir, "ai");
            return AppDataAiDirectory;
        }
    }

    public static string AppDataAiDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Renamer",
        "ai");

    public static string ResolveActiveAiDirectory(AiModelPreset? preset = null)
    {
        if (preset is not null && AiModelCatalog.IsPresetPresentInDir(SidecarAiDirectory, preset))
            return SidecarAiDirectory;
        if (preset is not null && AiModelCatalog.IsPresetPresentInDir(AppDataAiDirectory, preset))
            return AppDataAiDirectory;
        if (File.Exists(Path.Combine(SidecarAiDirectory, "llama-server.exe")))
            return SidecarAiDirectory;

        string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrEmpty(exeDir) &&
            Path.GetFileName(exeDir).Equals("Renamer", StringComparison.OrdinalIgnoreCase))
        {
            return SidecarAiDirectory;
        }

        return AppDataAiDirectory;
    }

    public bool IsPresetInstalled(AiModelPreset preset)
        => AiModelCatalog.IsPresetPresentInDir(SidecarAiDirectory, preset) ||
           AiModelCatalog.IsPresetPresentInDir(AppDataAiDirectory, preset);

    public AiModelPreset GetPreferredStartupPreset(IReadOnlyList<AiModelPreset> displayPresets)
    {
        var rec = AiModelCatalog.RecommendPresetForHardware(AiModelCatalog.DetectHardwareProfile());
        var installed = displayPresets.Where(IsPresetInstalled).ToList();
        if (installed.Count > 0)
        {
            return installed.FirstOrDefault(p => string.Equals(p.Id, rec.Id, StringComparison.OrdinalIgnoreCase))
                ?? installed.OrderByDescending(p => p.ApproxSizeMb).First();
        }

        return displayPresets.FirstOrDefault(p => string.Equals(p.Id, rec.Id, StringComparison.OrdinalIgnoreCase))
            ?? displayPresets[0];
    }

    public async Task EnsureInstalledAsync(
        AiModelPreset preset,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken ct)
    {
        string targetDir = ResolveActiveAiDirectory(preset);
        await AiModelCatalog.EnsurePresetDownloadedAsync(_downloadClient, targetDir, preset, progress, ct);
    }

    public async Task EnsureServerRunningAsync(
        AiModelPreset preset,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken ct)
    {
        if (_serverProcess is { HasExited: false } && _loadedPresetId == preset.Id && _activePort > 0)
        {
            if (await IsHealthyAsync(_activePort, ct))
                return;
        }

        StopServer();

        string aiDir = ResolveActiveAiDirectory(preset);
        string serverExe = Path.Combine(aiDir, "llama-server.exe");
        string modelPath = Path.Combine(aiDir, preset.ModelFile);
        string mmprojPath = Path.Combine(aiDir, preset.MmprojFile);

        if (!File.Exists(serverExe) || !File.Exists(modelPath) || !File.Exists(mmprojPath))
            throw new FileNotFoundException("Les fichiers du modèle IA local sont incomplets.");

        progress?.Report((10, $"Démarrage de {preset.Id} en local..."));

        if (!await TryStartServerAsync(aiDir, serverExe, modelPath, mmprojPath, gpuLayers: "auto", extraDeviceArgs: "", ct))
        {
            progress?.Report((20, "GPU indisponible, bascule sur processeur (CPU)..."));
            if (!await TryStartServerAsync(aiDir, serverExe, modelPath, mmprojPath, gpuLayers: "0", extraDeviceArgs: "--device none", ct))
                throw new InvalidOperationException("Impossible de démarrer le serveur IA local (llama-server.exe).");
        }

        _loadedPresetId = preset.Id;
    }

    public async Task<string> DescribeMediaAsSlugAsync(
        MediaItem item,
        string? preferredCategories,
        CancellationToken ct)
        => (await ClassifyAndDescribeMediaAsync(item, null, preferredCategories, ct)).Slug;

    public async Task<AiMediaClassification> ClassifyAndDescribeMediaAsync(
        MediaItem item,
        IReadOnlyList<string>? targetFolders,
        string? preferredCategories,
        CancellationToken ct)
    {
        if (_serverProcess is null || _serverProcess.HasExited || _activePort <= 0)
            throw new InvalidOperationException("Le serveur IA local n'est pas actif.");

        string? base64Jpeg = await Task.Run(() => EncodeMediaToBase64Jpeg(item), ct);
        if (string.IsNullOrEmpty(base64Jpeg))
            return new AiMediaClassification(string.Empty, null);

        var folders = targetFolders?
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .Select(f => f.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        string cleanCats = (preferredCategories ?? string.Empty).Trim();
        string systemPrompt;
        string userPrompt;

        if (folders.Count > 0)
        {
            string folderList = string.Join(" | ", folders);
            string hintExtra = string.IsNullOrEmpty(cleanCats) ? string.Empty : $" Mots utiles : {cleanCats}.";
            systemPrompt =
                $"Tu classes des photos et videos dans une liste exacte de dossiers : [{folderList}].{hintExtra} " +
                "Choisis le dossier qui correspond le mieux au sujet principal, ou ecris AUTRE si aucun dossier de la liste ne convient. " +
                "Ajoute ensuite un theme court (1 ou 2 mots en francais sans accent separes par un tiret). " +
                "Reponds UNIQUEMENT sous la forme : NOM_DOSSIER | theme-court (exemple : " + folders[0] + " | sujet). Aucune phrase.";
            userPrompt = $"Classe dans [{folderList}] ou AUTRE. Format exact : DOSSIER | theme-court";
        }
        else
        {
            systemPrompt = string.IsNullOrEmpty(cleanCats)
                ? "Tu decris objectivement le sujet exact de n'importe quelle photo ou video (tout type de contenu : scene, objet, lieu, document, personne, animal, vehicule, nourriture, nature, ecran, etc.) en 1 ou 2 mots simples en francais, en minuscules sans accent, separes par un tiret. Sois precis sur ce qui est visible sans inventer. Reponds UNIQUEMENT par ces 1 ou 2 mots. Aucune phrase, aucun article, aucune ponctuation."
                : $"Tu classes des photos et videos en francais. Choisis en priorite le mot ou theme le plus adapte dans cette liste : {cleanCats}. Si aucun mot de la liste ne convient, decris objectivement le sujet principal en 1 ou 2 mots simples en francais sans accent. Reponds UNIQUEMENT par ces 1 ou 2 mots separes par un tiret, sans phrase ni ponctuation.";

            userPrompt = string.IsNullOrEmpty(cleanCats)
                ? "Quel est le sujet principal exact de cette image (1 ou 2 mots simples en francais) ?"
                : $"Classe cette image en choisissant dans ({cleanCats}) ou decris-la en 1 ou 2 mots simples :";
        }

        var payload = new
        {
            temperature = 0.1,
            max_tokens = 48,
            chat_template_kwargs = new { enable_thinking = false },
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "image_url", image_url = new { url = $"data:image/jpeg;base64,{base64Jpeg}" } },
                        new { type = "text", text = userPrompt }
                    }
                }
            }
        };

        string url = $"http://127.0.0.1:{_activePort}/v1/chat/completions";
        using var response = await _inferenceClient.PostAsJsonAsync(url, payload, ct);
        response.EnsureSuccessStatusCode();

        await using var respStream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(respStream, cancellationToken: ct);
        string raw = ExtractContentFromChatResponse(doc.RootElement);

        if (folders.Count > 0)
            return ParseFolderAndSlugResponse(raw, folders);

        return new AiMediaClassification(CleanAiResponseToSlug(raw), null);
    }

    public AiMediaClassification ParseFolderAndSlugResponse(string rawResponse, IReadOnlyList<string> allowedFolders)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            return new AiMediaClassification(string.Empty, null);

        string cleaned = ThinkBlockRegex().Replace(rawResponse, " ")
            .Replace("```", " ")
            .Replace("**", " ")
            .Trim();
        var lines = cleaned.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        cleaned = lines.FirstOrDefault() ?? string.Empty;
        if (string.IsNullOrEmpty(cleaned))
            return new AiMediaClassification(string.Empty, null);

        string? matchedFolder = null;
        string slugSource = cleaned;

        int pipeIdx = cleaned.IndexOf('|');
        if (pipeIdx >= 0)
        {
            string left = cleaned[..pipeIdx].Trim();
            string right = cleaned[(pipeIdx + 1)..].Trim();
            matchedFolder = ResolveMatchingFolder(left, allowedFolders);
            slugSource = string.IsNullOrWhiteSpace(right) ? left : right;
        }
        else
        {
            int colonIdx = cleaned.IndexOf(':');
            if (colonIdx > 0 && colonIdx < cleaned.Length - 1)
            {
                string left = cleaned[..colonIdx].Trim();
                string right = cleaned[(colonIdx + 1)..].Trim();
                string? folderFromLeft = ResolveMatchingFolder(left, allowedFolders);
                if (folderFromLeft is not null || IsNeutralFolderToken(left))
                {
                    matchedFolder = folderFromLeft;
                    slugSource = right;
                }
            }

            if (matchedFolder is null)
            {
                matchedFolder = ResolveMatchingFolder(cleaned, allowedFolders);
            }
        }

        string slug = CleanAiResponseToSlug(slugSource);
        if (string.IsNullOrEmpty(slug) && matchedFolder is not null)
            slug = _naming.SanitizeSlug(matchedFolder, "-", lowercase: true, stripAccents: true);

        return new AiMediaClassification(slug, matchedFolder);
    }

    private string? ResolveMatchingFolder(string candidate, IReadOnlyList<string> allowedFolders)
    {
        if (string.IsNullOrWhiteSpace(candidate) || allowedFolders.Count == 0)
            return null;

        string normCandidate = _naming.SanitizeSlug(candidate.Replace("```", " ").Replace("\"", " "), "-", lowercase: true, stripAccents: true);
        if (string.IsNullOrEmpty(normCandidate) || IsNeutralFolderToken(normCandidate))
            return null;

        var normalizedMap = allowedFolders
            .Select(f => (Original: f, Norm: _naming.SanitizeSlug(f, "-", lowercase: true, stripAccents: true)))
            .Where(x => !string.IsNullOrEmpty(x.Norm))
            .ToList();

        var exact = normalizedMap.FirstOrDefault(x => string.Equals(x.Norm, normCandidate, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(exact.Original))
            return exact.Original;

        string wrappedCandidate = $"-{normCandidate}-";
        var contained = normalizedMap
            .OrderByDescending(x => x.Norm.Length)
            .FirstOrDefault(x => wrappedCandidate.Contains($"-{x.Norm}-", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(contained.Original))
            return contained.Original;

        var prefixMatch = normalizedMap
            .OrderByDescending(x => x.Norm.Length)
            .FirstOrDefault(x => x.Norm.Contains(normCandidate, StringComparison.OrdinalIgnoreCase) && normCandidate.Length >= 3);
        return string.IsNullOrEmpty(prefixMatch.Original) ? null : prefixMatch.Original;
    }

    private bool IsNeutralFolderToken(string rawOrNormalized)
    {
        string norm = _naming.SanitizeSlug(rawOrNormalized, "-", lowercase: true, stripAccents: true);
        if (norm is "autre" or "aucun" or "aucune" or "racine" or "none" or "other" or "divers" or "nom-dossier")
            return true;

        string? last = norm.Split('-', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return last is "autre" or "aucun" or "aucune" or "racine" or "none" or "other" or "divers";
    }

    public static string ExtractContentFromChatResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("choices", out JsonElement choices) ||
            choices.ValueKind != JsonValueKind.Array ||
            choices.GetArrayLength() == 0)
        {
            return string.Empty;
        }

        JsonElement first = choices[0];
        if (!first.TryGetProperty("message", out JsonElement msg) || msg.ValueKind != JsonValueKind.Object)
            return string.Empty;

        if (msg.TryGetProperty("content", out JsonElement contentEl) && contentEl.ValueKind == JsonValueKind.String)
        {
            string? text = contentEl.GetString();
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        if (msg.TryGetProperty("reasoning_content", out JsonElement reasoningEl) && reasoningEl.ValueKind == JsonValueKind.String)
            return reasoningEl.GetString() ?? string.Empty;

        return string.Empty;
    }

    public string CleanAiResponseToSlug(string rawResponse)
    {
        if (string.IsNullOrWhiteSpace(rawResponse))
            return string.Empty;

        string cleaned = ThinkBlockRegex().Replace(rawResponse, " ").Trim();
        cleaned = cleaned.Replace("```", " ").Replace("\"", " ").Replace("'", " ");

        int newlineIdx = cleaned.IndexOfAny(['\r', '\n']);
        if (newlineIdx > 0)
            cleaned = cleaned[..newlineIdx];

        cleaned = ExtensionSuffixRegex().Replace(cleaned.Trim(), string.Empty);

        bool stripped;
        do
        {
            stripped = false;
            string lower = cleaned.TrimStart().ToLowerInvariant();
            foreach (string prefix in FillerPrefixes.OrderByDescending(p => p.Length))
            {
                if (lower.StartsWith(prefix, StringComparison.Ordinal))
                {
                    cleaned = cleaned.TrimStart()[prefix.Length..].TrimStart();
                    stripped = true;
                    break;
                }
            }
        }
        while (stripped);

        string slug = _naming.SanitizeSlug(cleaned.Replace('_', ' '), "-", lowercase: true, stripAccents: true);
        if (string.IsNullOrEmpty(slug))
            return string.Empty;

        var rawTokens = slug.Split('-', StringSplitOptions.RemoveEmptyEntries);
        var meaningful = rawTokens.Where(t => !StopWords.Contains(t)).Take(2).ToList();
        if (meaningful.Count == 0)
            meaningful = rawTokens.Take(2).ToList();

        string joined = string.Join('-', meaningful);
        if (joined.Length > 28)
            joined = meaningful[0].Length <= 28 ? meaningful[0] : meaningful[0][..28].TrimEnd('-');

        return joined;
    }

    public void StopServer()
    {
        _loadedPresetId = null;
        _activePort = 0;

        if (_serverProcess is not null)
        {
            try
            {
                if (!_serverProcess.HasExited)
                {
                    _serverProcess.Kill(entireProcessTree: true);
                    _serverProcess.WaitForExit(3000);
                }
            }
            catch
            {
                // Ignore if already exited.
            }
            finally
            {
                _serverProcess.Dispose();
                _serverProcess = null;
            }
        }

        if (_jobHandle is not null)
        {
            _jobHandle.Dispose();
            _jobHandle = null;
        }
    }

    private async Task<bool> TryStartServerAsync(
        string aiDir,
        string serverExe,
        string modelPath,
        string mmprojPath,
        string gpuLayers,
        string extraDeviceArgs,
        CancellationToken ct)
    {
        int port = FindFreeTcpPort();
        string args = BuildServerArguments(modelPath, mmprojPath, port, gpuLayers, extraDeviceArgs);

        var psi = new ProcessStartInfo
        {
            FileName = serverExe,
            Arguments = args,
            WorkingDirectory = aiDir,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var proc = Process.Start(psi);
        if (proc is null)
            return false;

        var job = AttachKillOnCloseJob(proc);

        _serverProcess = proc;
        _jobHandle = job;
        _activePort = port;

        var deadline = DateTime.UtcNow.AddSeconds(120);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
            {
                StopServer();
                return false;
            }

            if (await IsHealthyAsync(port, ct))
                return true;

            await Task.Delay(250, ct);
        }

        StopServer();
        return false;
    }

    private async Task<bool> IsHealthyAsync(int port, CancellationToken ct)
    {
        try
        {
            using var resp = await _inferenceClient.GetAsync($"http://127.0.0.1:{port}/health", ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public static string BuildServerArguments(
        string modelPath,
        string mmprojPath,
        int port,
        string gpuLayers = "auto",
        string extraDeviceArgs = "")
        => $"-m \"{modelPath}\" -mm \"{mmprojPath}\" --host 127.0.0.1 --port {port} -c 2048 -np 1 -ngl {gpuLayers} {extraDeviceArgs} --reasoning off --reasoning-budget 0 --no-webui --log-disable".Replace("  ", " ", StringComparison.Ordinal);

    private string? EncodeMediaToBase64Jpeg(MediaItem item)
    {
        if (string.IsNullOrWhiteSpace(item.SourcePath) || !File.Exists(item.SourcePath))
            return null;

        try
        {
            BitmapSource? src = null;

            if (item.MediaKind == MediaKind.Photo)
            {
                try
                {
                    using var fs = new FileStream(item.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = 448;
                    bmp.StreamSource = fs;
                    bmp.EndInit();
                    bmp.Freeze();
                    src = bmp;
                }
                catch
                {
                    // Fallback to Windows Shell/WIC decoder (handles HEIC, WebP, etc. via system codecs).
                    src = _thumbnails.GetThumbnail(item.SourcePath, MediaKind.Photo, 448) as BitmapSource;
                }
            }
            else
            {
                src = _thumbnails.GetThumbnail(item.SourcePath, MediaKind.Video, 448) as BitmapSource;
            }

            if (src is null)
                return null;

            if (src.PixelWidth > 448 || src.PixelHeight > 448)
            {
                double scale = 448.0 / Math.Max(src.PixelWidth, src.PixelHeight);
                var scaled = new TransformedBitmap(src, new ScaleTransform(scale, scale));
                scaled.Freeze();
                src = scaled;
            }

            if (src.Format != PixelFormats.Bgr24 && src.Format != PixelFormats.Bgr32)
            {
                var converted = new FormatConvertedBitmap(src, PixelFormats.Bgr24, null, 0);
                converted.Freeze();
                src = converted;
            }

            using var ms = new MemoryStream();
            var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
            encoder.Frames.Add(BitmapFrame.Create(src));
            encoder.Save(ms);
            return Convert.ToBase64String(ms.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static int FindFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeFileHandle hJob,
        int jobObjectInfoClass,
        ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
        int cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle hJob, IntPtr hProcess);

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    private static SafeFileHandle? AttachKillOnCloseJob(Process proc)
    {
        try
        {
            var hJob = CreateJobObjectW(IntPtr.Zero, null);
            if (hJob.IsInvalid)
            {
                hJob.Dispose();
                return null;
            }

            const int JobObjectExtendedLimitInformation = 9;
            const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;

            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;

            if (!SetInformationJobObject(hJob, JobObjectExtendedLimitInformation, ref info, Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>()) ||
                !AssignProcessToJobObject(hJob, proc.Handle))
            {
                hJob.Dispose();
                return null;
            }

            return hJob;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopServer();
        _inferenceClient.Dispose();
        _downloadClient.Dispose();
    }

    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"\.(jpg|jpeg|png|mp4|mov|webp)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtensionSuffixRegex();
}
