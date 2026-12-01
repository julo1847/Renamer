// src/Renamer/Services/AiModelCatalog.cs
// C# 12 / .NET 8 / Windows x64 / Shared by Renamer.exe and Renamer-Setup.exe

using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace Renamer.Services;

public sealed record AiModelPreset(
    string Id,
    string DisplayName,
    string ModelFile,
    string ModelUrl,
    string MmprojFile,
    string MmprojUrl,
    int ApproxSizeMb);

public sealed record PcHardwareProfile(
    string GpuName,
    long GpuVramMb,
    long SystemRamMb,
    int CpuCores)
{
    public string SummaryLabel
    {
        get
        {
            double ramGb = SystemRamMb / 1024.0;
            if (!string.IsNullOrWhiteSpace(GpuName) && GpuVramMb >= 512)
            {
                double vramGb = GpuVramMb / 1024.0;
                return $"{GpuName} ({vramGb:0.#} Go VRAM) • {ramGb:0} Go RAM";
            }
            if (!string.IsNullOrWhiteSpace(GpuName))
                return $"{GpuName} • {ramGb:0} Go RAM";
            return $"Processeur {CpuCores} cœurs • {ramGb:0} Go RAM";
        }
    }
}

public static class AiModelCatalog
{
    public const string LlamaCppVulkanZipUrl =
        "https://github.com/ggml-org/llama.cpp/releases/download/b12774/llama-b12774-bin-win-vulkan-x64.zip";

    public static IReadOnlyList<AiModelPreset> Presets { get; } =
    [
        new AiModelPreset(
            Id: "qwen3-vl-2b",
            DisplayName: "Qwen3-VL 2B • ~1,5 Go (PC standard)",
            ModelFile: "Qwen3VL-2B-Instruct-Q4_K_M.gguf",
            ModelUrl: "https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/main/Qwen3VL-2B-Instruct-Q4_K_M.gguf",
            MmprojFile: "mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf",
            MmprojUrl: "https://huggingface.co/Qwen/Qwen3-VL-2B-Instruct-GGUF/resolve/main/mmproj-Qwen3VL-2B-Instruct-Q8_0.gguf",
            ApproxSizeMb: 1480),
        new AiModelPreset(
            Id: "smolvlm2-500m",
            DisplayName: "SmolVLM2 500M • ~520 Mo (petit PC / sans carte graphique)",
            ModelFile: "SmolVLM2-500M-Video-Instruct-Q8_0.gguf",
            ModelUrl: "https://huggingface.co/ggml-org/SmolVLM2-500M-Video-Instruct-GGUF/resolve/main/SmolVLM2-500M-Video-Instruct-Q8_0.gguf",
            MmprojFile: "mmproj-SmolVLM2-500M-Video-Instruct-Q8_0.gguf",
            MmprojUrl: "https://huggingface.co/ggml-org/SmolVLM2-500M-Video-Instruct-GGUF/resolve/main/mmproj-SmolVLM2-500M-Video-Instruct-Q8_0.gguf",
            ApproxSizeMb: 520),
        new AiModelPreset(
            Id: "qwen3.5-4b",
            DisplayName: "Qwen3.5 4B • ~3,4 Go (bon PC / GPU 6-8 Go VRAM)",
            ModelFile: "Qwen3.5-4B-Q4_K_M.gguf",
            ModelUrl: "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/main/Qwen3.5-4B-Q4_K_M.gguf",
            MmprojFile: "mmproj-Qwen3.5-4B-F16.gguf",
            MmprojUrl: "https://huggingface.co/unsloth/Qwen3.5-4B-GGUF/resolve/main/mmproj-F16.gguf",
            ApproxSizeMb: 3410),
        new AiModelPreset(
            Id: "qwen3.5-9b",
            DisplayName: "Qwen3.5 9B • ~6,6 Go (gros PC gamer / GPU 10-12+ Go VRAM, RTX)",
            ModelFile: "Qwen3.5-9B-Q4_K_M.gguf",
            ModelUrl: "https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/main/Qwen3.5-9B-Q4_K_M.gguf",
            MmprojFile: "mmproj-Qwen3.5-9B-F16.gguf",
            MmprojUrl: "https://huggingface.co/unsloth/Qwen3.5-9B-GGUF/resolve/main/mmproj-F16.gguf",
            ApproxSizeMb: 6600)
    ];

    public static PcHardwareProfile DetectHardwareProfile()
    {
        long ramMb = DetectSystemRamMb();
        var (gpuName, gpuVramMb) = DetectBestHardwareGpu();
        return new PcHardwareProfile(gpuName, gpuVramMb, ramMb, Environment.ProcessorCount);
    }

    public static AiModelPreset RecommendPresetForHardware(PcHardwareProfile hw)
    {
        if (hw.GpuVramMb >= 9500 && hw.SystemRamMb >= 14000)
            return Presets[3]; // Qwen3.5 9B

        if ((hw.GpuVramMb >= 5500 && hw.SystemRamMb >= 7500) ||
            (hw.SystemRamMb >= 28000 && hw.CpuCores >= 12))
            return Presets[2]; // Qwen3.5 4B

        if (hw.GpuVramMb >= 3500 || hw.SystemRamMb >= 7500)
            return Presets[0]; // Qwen3-VL 2B

        return Presets[1]; // SmolVLM2 500M
    }

    public static (IReadOnlyList<AiModelPreset> Items, AiModelPreset Recommended, PcHardwareProfile Hardware) BuildDisplayPresetsForCurrentPc()
    {
        var hw = DetectHardwareProfile();
        var rec = RecommendPresetForHardware(hw);
        var tagged = Presets
            .Select(p => string.Equals(p.Id, rec.Id, StringComparison.OrdinalIgnoreCase)
                ? p with { DisplayName = $"{p.DisplayName} ★ Recommandé pour ce PC" }
                : p)
            .ToList();
        var recommendedTagged = tagged.First(p => string.Equals(p.Id, rec.Id, StringComparison.OrdinalIgnoreCase));
        return (tagged, recommendedTagged, hw);
    }

    private static long DetectSystemRamMb()
    {
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
                return (long)(mem.ullTotalPhys / (1024UL * 1024UL));
        }
        catch
        {
            // Fall through to GC info fallback.
        }

        long gcBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return gcBytes > 0 ? gcBytes / (1024L * 1024L) : 8192;
    }

    private static (string Name, long VramMb) DetectBestHardwareGpu()
    {
        IDXGIFactory1? factory = null;
        string bestName = string.Empty;
        long bestVramMb = 0;

        try
        {
            Guid iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory is null)
                return (string.Empty, 0);

            for (uint i = 0; factory.EnumAdapters1(i, out IDXGIAdapter1? adapter) == 0 && adapter is not null; i++)
            {
                try
                {
                    if (adapter.GetDesc1(out DXGI_ADAPTER_DESC1 desc) == 0)
                    {
                        const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
                        if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0)
                            continue;

                        long vramMb = (long)((ulong)desc.DedicatedVideoMemory / (1024UL * 1024UL));
                        string name = (desc.Description ?? string.Empty).Trim();
                        if (vramMb > bestVramMb || (bestVramMb == 0 && string.IsNullOrEmpty(bestName) && !string.IsNullOrEmpty(name)))
                        {
                            bestVramMb = vramMb;
                            bestName = name;
                        }
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(adapter))
                        Marshal.ReleaseComObject(adapter);
                }
            }
        }
        catch
        {
            // Non-fatal if DXGI unavailable.
        }
        finally
        {
            if (factory is not null && Marshal.IsComObject(factory))
                Marshal.ReleaseComObject(factory);
        }

        return (bestName, bestVramMb);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public ulong AdapterLuid;
        public uint Flags;
    }

    [ComImport]
    [Guid("770aae78-f26f-4dba-a829-253c83d1b387")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr data);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
        [PreserveSig] int EnumAdapters(uint adapter, out IntPtr adapterOut);
        [PreserveSig] int MakeWindowAssociation(IntPtr windowHandle, uint flags);
        [PreserveSig] int GetWindowAssociation(out IntPtr windowHandle);
        [PreserveSig] int CreateSwapChain(IntPtr device, IntPtr desc, out IntPtr swapChain);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr adapterOut);
        [PreserveSig] int EnumAdapters1(uint adapter, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1? adapterOut);
        [PreserveSig] int IsCurrent();
    }

    [ComImport]
    [Guid("29038f61-3839-4626-91fd-086879011a05")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr unknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr data);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr parent);
        [PreserveSig] int EnumOutputs(uint output, out IntPtr outputOut);
        [PreserveSig] int GetDesc(IntPtr desc);
        [PreserveSig] int CheckInterfaceSupport(ref Guid interfaceName, out long umdVersion);
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1? factory);

    public static bool IsPresetPresentInDir(string dir, AiModelPreset preset)
        => File.Exists(Path.Combine(dir, "llama-server.exe")) &&
           File.Exists(Path.Combine(dir, preset.ModelFile)) &&
           File.Exists(Path.Combine(dir, preset.MmprojFile));

    public static async Task EnsurePresetDownloadedAsync(
        HttpClient downloadClient,
        string targetAiDir,
        AiModelPreset preset,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetAiDir);

        string serverPath = Path.Combine(targetAiDir, "llama-server.exe");
        if (!File.Exists(serverPath))
        {
            string zipPath = Path.Combine(targetAiDir, "llama-vulkan.zip.part");
            try
            {
                await DownloadFileAsync(downloadClient, LlamaCppVulkanZipUrl, zipPath, "Téléchargement moteur IA (llama.cpp Vulkan 37 Mo)", progress, ct);
                progress?.Report((95, "Extraction du moteur IA..."));
                using (var archive = ZipFile.OpenRead(zipPath))
                {
                    archive.ExtractToDirectory(targetAiDir, overwriteFiles: true);
                }
            }
            finally
            {
                if (File.Exists(zipPath))
                    File.Delete(zipPath);
            }
        }

        string modelPath = Path.Combine(targetAiDir, preset.ModelFile);
        if (!File.Exists(modelPath))
            await DownloadFileAsync(downloadClient, preset.ModelUrl, modelPath, $"Téléchargement modèle {preset.ModelFile}", progress, ct);

        string mmprojPath = Path.Combine(targetAiDir, preset.MmprojFile);
        if (!File.Exists(mmprojPath))
            await DownloadFileAsync(downloadClient, preset.MmprojUrl, mmprojPath, $"Téléchargement encodeur vision {preset.MmprojFile}", progress, ct);
    }

    public static async Task DownloadFileAsync(
        HttpClient downloadClient,
        string url,
        string finalPath,
        string label,
        IProgress<(int Percent, string Message)>? progress,
        CancellationToken ct)
    {
        string partPath = finalPath.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
            ? finalPath
            : finalPath + ".part";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("Renamer/1.0");

            using var resp = await downloadClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? -1L;
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long readTotal = 0;
                int lastReportedPct = -1;

                while (true)
                {
                    int read = await src.ReadAsync(buffer, ct);
                    if (read == 0) break;

                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;

                    if (total > 0)
                    {
                        int pct = (int)Math.Clamp(readTotal * 100 / total, 0, 100);
                        if (pct != lastReportedPct)
                        {
                            lastReportedPct = pct;
                            double doneMb = readTotal / (1024.0 * 1024.0);
                            double totMb = total / (1024.0 * 1024.0);
                            progress?.Report((pct, $"{label} ({doneMb:0}/{totMb:0} Mo — {pct}%)"));
                        }
                    }
                    else
                    {
                        double doneMb = readTotal / (1024.0 * 1024.0);
                        progress?.Report((50, $"{label} ({doneMb:0} Mo)..."));
                    }
                }
            }

            if (!string.Equals(partPath, finalPath, StringComparison.OrdinalIgnoreCase))
                File.Move(partPath, finalPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(partPath))
            {
                try { File.Delete(partPath); } catch { }
            }
            throw;
        }
    }
}
