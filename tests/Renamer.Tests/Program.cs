// tests/Renamer.Tests/Program.cs
// C# 12 / .NET 8 / Windows x64 / Automated verification for Renamer

extern alias SetupAsm;

using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Renamer.Models;
using Renamer.Services;
using SetupPayloadReader = SetupAsm::Renamer.Setup.PayloadReader;
using SetupMainWindow = SetupAsm::Renamer.Setup.MainWindow;

namespace Renamer.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.WriteLine("=== Tests automatisés Renamer ===");

        RunTest("SanitizeSlug supprime accents, ligatures et espaces", TestSanitizeSlug);
        RunTest("Styles de renommage (Date+Mot, Mot+Date, Mot+N°, Nettoyer)", TestAllRenameStyles);
        RunTest("Évite toute collision avec les fichiers non cochés du dossier", TestUntouchedCollisionAvoidance);
        RunTest("Renommage sur place 2-passes (échange de noms + casse) et Rollback", TestTwoPassSwapAndRollback);
        RunTest("Classement auto en dossiers + création & rollback arborescence", TestAiFolderSortingAndRollback);
        RunTest("Miniatures photo réelles sans verrouillage fichier", TestThumbnailAndNonLocking);
        RunTest("Nettoyage réponses IA locale en thème court français", TestAiSlugCleaning);
        RunTest("Service désinstallation complète garde les dossiers système sûrs", TestUninstallGuardsAndScript);
        RunTest("Lecteur payload Setup EXE extrait app + modèles IA proprement", TestSetupPayloadExtraction);
        RunTest("Mise à jour GitHub Releases (parse JSON, semver, PE+SHA256, swap sans toucher ai\\)", TestGitHubUpdateService);
        RunTest("Interface WPF MainWindow + chargement dossier réel sans erreur", TestWpfWindowAndFolderScan);

        if (args.Contains("--live-ai", StringComparer.OrdinalIgnoreCase))
            RunTest("Inférence réelle IA locale (Qwen3-VL 2B + llama-server Vulkan)", TestLiveLocalAi);

        Console.WriteLine();
        Console.WriteLine($"Résultat : {_passed} réussi(s), {_failed} échoué(s).");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunTest(string name, Action body)
    {
        try
        {
            body();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            string detail = ex.InnerException is null ? ex.Message : $"{ex.Message} | Inner: {ex.InnerException.Message}";
            Console.WriteLine($"[FAIL] {name} -> {detail}");
        }
    }

    private static void AssertTrue(bool cond, string message)
    {
        if (!cond) throw new InvalidOperationException(message);
    }

    private static void TestSanitizeSlug()
    {
        var svc = new NamingService();
        string slug = svc.SanitizeSlug("Façade Sud — Château d'Œuf & Résidence!", "-");
        AssertTrue(slug == "facade-sud-chateau-d-oeuf-residence", $"Slug inattendu: '{slug}'");
    }

    private static void TestAllRenameStyles()
    {
        string dir = CreateTempDir();
        try
        {
            string p1 = Path.Combine(dir, "IMG_4521.jpg");
            string p2 = Path.Combine(dir, "Ma Photo Été!.jpg");
            File.WriteAllText(p1, "1");
            File.WriteAllText(p2, "2");

            var svc = new NamingService();
            List<MediaItem> MakeItems() =>
            [
                new MediaItem { SourcePath = p1, RootFolder = dir, OriginalFileName = "IMG_4521.jpg", Extension = ".jpg", DetectedDate = new DateTime(2025, 4, 12), CustomLabel = "peche" },
                new MediaItem { SourcePath = p2, RootFolder = dir, OriginalFileName = "Ma Photo Été!.jpg", Extension = ".jpg", DetectedDate = new DateTime(2025, 4, 12) }
            ];

            var items = MakeItems();
            svc.RecomputeInPlaceTargets(items, new RenameOptions { Style = RenamePatternStyle.DatePrefixCounter, Prefix = "sortie" });
            AssertTrue(items[0].ProposedFileName == "2025-04-12_sortie_peche_001.jpg", items[0].ProposedFileName);
            AssertTrue(items[1].ProposedFileName == "2025-04-12_sortie_002.jpg", items[1].ProposedFileName);

            items = MakeItems();
            svc.RecomputeInPlaceTargets(items, new RenameOptions { Style = RenamePatternStyle.PrefixCounter, Prefix = "sortie" });
            AssertTrue(items[0].ProposedFileName == "sortie_peche_001.jpg", items[0].ProposedFileName);

            items = MakeItems();
            svc.RecomputeInPlaceTargets(items, new RenameOptions { Style = RenamePatternStyle.CleanOriginalName });
            AssertTrue(items[1].ProposedFileName == "ma_photo_ete.jpg", items[1].ProposedFileName);

            items = MakeItems();
            svc.RecomputeInPlaceTargets(items, new RenameOptions { Style = RenamePatternStyle.PrefixCounter, Prefix = new string('a', 200) });
            AssertTrue(items[0].ProposedFileName.Length <= 130, $"Nom trop long : {items[0].ProposedFileName.Length}");

            string androidPhoto = Path.Combine(dir, "IMG20240715123045.jpg");
            File.WriteAllText(androidPhoto, "3");
            var (dt, dtSrc) = svc.ExtractMediaDate(androidPhoto);
            AssertTrue(dt == new DateTime(2024, 7, 15) && dtSrc == "Nom fichier", $"Date Android inattendue: {dt:yyyy-MM-dd} ({dtSrc})");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestUntouchedCollisionAvoidance()
    {
        string dir = CreateTempDir();
        try
        {
            string untouched = Path.Combine(dir, "chasse_001.jpg");
            string toRename = Path.Combine(dir, "IMG_9999.jpg");
            File.WriteAllText(untouched, "keep");
            File.WriteAllText(toRename, "rename");

            var items = new List<MediaItem>
            {
                new() { SourcePath = untouched, RootFolder = dir, OriginalFileName = "chasse_001.jpg", Extension = ".jpg", IsChecked = false },
                new() { SourcePath = toRename, RootFolder = dir, OriginalFileName = "IMG_9999.jpg", Extension = ".jpg", IsChecked = true }
            };

            var svc = new NamingService();
            svc.RecomputeInPlaceTargets(items, new RenameOptions { Style = RenamePatternStyle.PrefixCounter, Prefix = "chasse" });
            AssertTrue(items[1].ProposedFileName == "chasse_002.jpg", $"Collision détectée: {items[1].ProposedFileName}");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestTwoPassSwapAndRollback()
    {
        string dir = CreateTempDir();
        try
        {
            string f1 = Path.Combine(dir, "photo_002.jpg");
            string f2 = Path.Combine(dir, "photo_001.jpg");
            string f3 = Path.Combine(dir, "Photo_Case.JPG");
            File.WriteAllText(f1, "payload-A");
            File.WriteAllText(f2, "payload-B");
            File.WriteAllText(f3, "payload-C");

            var items = new List<MediaItem>
            {
                new() { SourcePath = f1, RootFolder = dir, OriginalFileName = "photo_002.jpg", Extension = ".jpg", IsChecked = true },
                new() { SourcePath = f2, RootFolder = dir, OriginalFileName = "photo_001.jpg", Extension = ".jpg", IsChecked = true },
                new() { SourcePath = f3, RootFolder = dir, OriginalFileName = "Photo_Case.JPG", Extension = ".jpg", IsChecked = true }
            };

            var svc = new NamingService();
            svc.RecomputeInPlaceTargets(items, new RenameOptions { Style = RenamePatternStyle.PrefixCounter, Prefix = "photo" });

            var exec = new FileExecutionService();
            var (manifest, errors) = exec.RenameInPlaceAsync(items, dir).GetAwaiter().GetResult();

            AssertTrue(errors.Count == 0 && manifest.Records.Count == 3, $"Erreurs: {errors.Count}");
            AssertTrue(File.ReadAllText(Path.Combine(dir, "photo_001.jpg")) == "payload-A", "Swap 1 incorrect");
            AssertTrue(File.ReadAllText(Path.Combine(dir, "photo_002.jpg")) == "payload-B", "Swap 2 incorrect");

            var (reverted, rbErrors) = exec.RollbackBatchAsync(manifest, items).GetAwaiter().GetResult();
            AssertTrue(rbErrors.Count == 0 && reverted == 3, "Rollback incomplet");
            AssertTrue(File.ReadAllText(f1) == "payload-A" && File.ReadAllText(f3) == "payload-C", "Restauration incorrecte");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestAiFolderSortingAndRollback()
    {
        AssertTrue(NamingService.SanitizeFolderSegment("../Windows") == string.Empty, "La traversée .. doit être rejetée");
        AssertTrue(NamingService.SanitizeFolderSegment("Pêche: Été/2025") == "Pêche Été 2025", "Nettoyage nom dossier incorrect");

        using var ai = new LocalAiService();
        var r1 = ai.ParseFolderAndSlugResponse("Pêche | carpe-riviere", ["Pêche", "Chasse", "Famille"]);
        AssertTrue(r1.TargetFolder == "Pêche" && r1.Slug == "carpe-riviere", $"Parse pipe échoué: {r1}");

        var r2 = ai.ParseFolderAndSlugResponse("peche : truite", ["Pêche", "Chasse"]);
        AssertTrue(r2.TargetFolder == "Pêche" && r2.Slug == "truite", $"Parse sans accent échoué: {r2}");

        var r3 = ai.ParseFolderAndSlugResponse("AUTRE | paysage-lac", ["Pêche", "Chasse"]);
        AssertTrue(r3.TargetFolder is null && r3.Slug == "paysage-lac", $"AUTRE ne doit pas assigner de dossier: {r3}");

        var r4 = ai.ParseFolderAndSlugResponse("Chasse", ["Pêche", "Chasse"]);
        AssertTrue(r4.TargetFolder == "Chasse" && r4.Slug == "chasse", $"Mot unique doit mapper dossier+slug: {r4}");

        var r5 = ai.ParseFolderAndSlugResponse("```\n**Pêche** | truite-riviere\n```", ["Pêche", "Chasse"]);
        AssertTrue(r5.TargetFolder == "Pêche" && r5.Slug == "truite-riviere", $"Parse bloc markdown échoué: {r5}");

        var r6 = ai.ParseFolderAndSlugResponse("Dossier : AUTRE | ciel-bleu", ["Pêche", "Chasse"]);
        AssertTrue(r6.TargetFolder is null && r6.Slug == "ciel-bleu", $"Dossier AUTRE préfixé mal géré: {r6}");

        string dir = CreateTempDir();
        try
        {
            string f1 = Path.Combine(dir, "IMG_001.jpg");
            string f2 = Path.Combine(dir, "IMG_002.jpg");
            File.WriteAllText(f1, "fish-A");
            File.WriteAllText(f2, "family-B");

            string pecheDir = Path.Combine(dir, "Pêche");
            Directory.CreateDirectory(pecheDir);
            File.WriteAllText(Path.Combine(pecheDir, "peche_001.jpg"), "existing-peche");

            var items = new List<MediaItem>
            {
                new() { SourcePath = f1, RootFolder = dir, OriginalFileName = "IMG_001.jpg", Extension = ".jpg", CustomLabel = "peche", TargetFolder = "Pêche" },
                new() { SourcePath = f2, RootFolder = dir, OriginalFileName = "IMG_002.jpg", Extension = ".jpg", CustomLabel = "repas", TargetFolder = "Famille" }
            };

            var naming = new NamingService();
            var opts = new RenameOptions { Style = RenamePatternStyle.PrefixCounter, SortIntoFolders = false };
            naming.RecomputeInPlaceTargets(items, opts);
            AssertTrue(Path.GetDirectoryName(items[0].ProposedFullPath) == dir, "SortIntoFolders=false doit garder les fichiers à la racine");

            opts.SortIntoFolders = true;
            naming.RecomputeInPlaceTargets(items, opts);
            AssertTrue(Path.GetFullPath(items[0].ProposedFullPath) == Path.GetFullPath(Path.Combine(pecheDir, "peche_002.jpg")), $"Collision dossier existant non évitée: {items[0].ProposedFullPath}");
            AssertTrue(Path.GetFullPath(items[1].ProposedFullPath) == Path.GetFullPath(Path.Combine(dir, "Famille", "repas_001.jpg")), $"Sous-dossier cible incorrect: {items[1].ProposedFullPath}");
            AssertTrue(items[0].Status == MediaItemStatus.Ready && items[1].Status == MediaItemStatus.Ready, "Statut Ready attendu pour déplacement");

            var exec = new FileExecutionService();
            var (manifest, errors) = exec.RenameInPlaceAsync(items, dir).GetAwaiter().GetResult();
            AssertTrue(errors.Count == 0 && manifest.Records.Count == 2, $"Erreurs exécution: {errors.Count}");
            AssertTrue(!File.Exists(f1) && !File.Exists(f2), "Anciens fichiers racine encore présents");
            AssertTrue(File.ReadAllText(Path.Combine(pecheDir, "peche_002.jpg")) == "fish-A", "Déplacement Pêche échoué");
            AssertTrue(File.ReadAllText(Path.Combine(dir, "Famille", "repas_001.jpg")) == "family-B", "Déplacement Famille échoué");
            AssertTrue(File.ReadAllText(Path.Combine(pecheDir, "peche_001.jpg")) == "existing-peche", "Fichier préexistant écrasé");

            var (reverted, rbErrors) = exec.RollbackBatchAsync(manifest, items).GetAwaiter().GetResult();
            AssertTrue(rbErrors.Count == 0 && reverted == 2, "Rollback inter-dossiers incomplet");
            AssertTrue(File.ReadAllText(f1) == "fish-A" && File.ReadAllText(f2) == "family-B", "Restauration racine incorrecte");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestThumbnailAndNonLocking()
    {
        string tempDir = CreateTempDir();
        try
        {
            string imgPath = Path.Combine(tempDir, "test_photo.png");
            var wb = new WriteableBitmap(64, 64, 96, 96, PixelFormats.Bgr32, null);
            using (var fs = File.Create(imgPath))
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(wb));
                enc.Save(fs);
            }

            var thumbs = new ShellThumbnailService();
            var img = thumbs.GetThumbnail(imgPath, MediaKind.Photo, 128);
            AssertTrue(img is not null, "Miniature non extraite");

            string movedPath = Path.Combine(tempDir, "moved_photo.png");
            File.Move(imgPath, movedPath);
            AssertTrue(File.Exists(movedPath), "Fichier verrouillé après miniature");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestAiSlugCleaning()
    {
        using var ai = new LocalAiService();
        AssertTrue(ai.CleanAiResponseToSlug("<think>ok</think>\nVoici une photo de Pêche au Poisson.jpg") == "peche-poisson", "Échec peche-poisson");
        AssertTrue(ai.CleanAiResponseToSlug("```un pigeon dans la foret```") == "pigeon-foret", "Échec pigeon-foret");
        AssertTrue(ai.CleanAiResponseToSlug("chasse") == "chasse", "Échec mot unique");

        using (var d1 = System.Text.Json.JsonDocument.Parse("""{"choices":[{"message":{"content":"peche"}}]}"""))
            AssertTrue(LocalAiService.ExtractContentFromChatResponse(d1.RootElement) == "peche", "Extraction JSON content");
        using (var d2 = System.Text.Json.JsonDocument.Parse("""{"choices":[{"message":{"content":null,"reasoning_content":"foret"}}]}"""))
            AssertTrue(LocalAiService.ExtractContentFromChatResponse(d2.RootElement) == "foret", "Fallback reasoning_content");
        using (var d3 = System.Text.Json.JsonDocument.Parse("""{"choices":[]}"""))
            AssertTrue(LocalAiService.ExtractContentFromChatResponse(d3.RootElement) == string.Empty, "Tableau choices vide géré");

        AssertTrue(LocalAiService.Presets.Count == 4, $"4 presets attendus, obtenu {LocalAiService.Presets.Count}");
        AssertTrue(LocalAiService.Presets.Select(p => p.MmprojFile).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 4, "Collision mmproj détectée entre modèles");
        AssertTrue(LocalAiService.Presets.All(p => p.DisplayName.Contains('(') && p.DisplayName.Contains(')')), "Chaque modèle doit indiquer entre parenthèses pour quel PC l'utiliser");

        string serverArgs = LocalAiService.BuildServerArguments(@"C:\ai\m.gguf", @"C:\ai\mm.gguf", 18080);
        AssertTrue(serverArgs.Contains("-np 1", StringComparison.Ordinal), "Slot unique -np 1 requis");
        AssertTrue(serverArgs.Contains("--reasoning-budget 0", StringComparison.Ordinal), "Budget réflexion 0 requis pour Qwen3.5");

        AssertTrue(AiModelCatalog.RecommendPresetForHardware(new PcHardwareProfile("RTX 4070 SUPER", 12000, 16000, 12)).Id == "qwen3.5-9b", "Gros PC 12Go VRAM doit recommander 9B");
        AssertTrue(AiModelCatalog.RecommendPresetForHardware(new PcHardwareProfile("RTX 4060", 8000, 16000, 12)).Id == "qwen3.5-4b", "Bon PC 8Go VRAM doit recommander 4B");
        AssertTrue(AiModelCatalog.RecommendPresetForHardware(new PcHardwareProfile("Intel UHD", 128, 16000, 8)).Id == "qwen3-vl-2b", "PC standard doit recommander 2B");
        AssertTrue(AiModelCatalog.RecommendPresetForHardware(new PcHardwareProfile("Intel HD", 128, 4096, 4)).Id == "smolvlm2-500m", "Petit PC 4Go RAM doit recommander 500M");

        var (_, rec, hw) = AiModelCatalog.BuildDisplayPresetsForCurrentPc();
        Console.WriteLine($"  [HW] {hw.SummaryLabel} -> {rec.Id}");
        AssertTrue(hw.SystemRamMb > 0 && hw.CpuCores >= 1, $"Profil PC invalide: {hw.SummaryLabel}");
        AssertTrue(rec.Id == AiModelCatalog.RecommendPresetForHardware(hw).Id, $"Recommandation incohérente pour ce PC : {hw.SummaryLabel} -> {rec.Id}");
    }

    private static void TestUninstallGuardsAndScript()
    {
        AssertTrue(UninstallService.IsDedicatedInstallFolder(UninstallService.StandardInstallDirectory), "Dossier standard non reconnu");
        AssertTrue(UninstallService.IsDedicatedInstallFolder(@"C:\Custom\Renamer"), "Dossier nommé Renamer non reconnu");
        AssertTrue(!UninstallService.IsDedicatedInstallFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)), "Bureau ne doit jamais être considéré dédié");
        AssertTrue(!UninstallService.IsDedicatedInstallFolder(@"C:\Users\jules\Downloads"), "Downloads ne doit jamais être considéré dédié");
        AssertTrue(!UninstallService.IsDedicatedInstallFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")), "Dossier Programs parent ne doit pas être considéré dédié");

        string cmdArgs = UninstallService.BuildPostExitCleanupCommand(@"C:\Temp\cleanup.tmp", @"C:\Custom\Renamer");
        AssertTrue(!cmdArgs.Contains("powershell", StringComparison.OrdinalIgnoreCase), "PowerShell ne doit plus être utilisé");
        AssertTrue(!cmdArgs.Contains("EncodedCommand", StringComparison.OrdinalIgnoreCase), "EncodedCommand ne doit plus être utilisé");
        AssertTrue(cmdArgs.Contains("cleanup.tmp", StringComparison.Ordinal), "Suppression temp manquante");
        AssertTrue(cmdArgs.Contains(".net\\Renamer", StringComparison.Ordinal), "Nettoyage cache .net manquant");

        string tempRoot = CreateTempDir();
        try
        {
            // 1) Custom install folder containing only Renamer.exe + ai/ must delete folder itself
            string customInstall = Path.Combine(tempRoot, "MonDossierCustom");
            Directory.CreateDirectory(Path.Combine(customInstall, "ai"));
            string fakeExe = Path.Combine(customInstall, "Renamer.exe");
            File.WriteAllText(fakeExe, "EXE");
            File.WriteAllText(Path.Combine(customInstall, "ai", "model.gguf"), "MODEL");

            using var ai = new LocalAiService();
            var uninstaller = new UninstallService();
            uninstaller.ExecuteCompleteUninstall(ai, fakeExe, launchPostExitCleanup: false);
            AssertTrue(!Directory.Exists(customInstall), "Le dossier d'installation lui-même aurait dû être supprimé");

            // 2) Custom non-Renamer folder that also holds user photos must keep the user photo & folder safe
            string mixedDir = Path.Combine(tempRoot, "MesPhotos");
            Directory.CreateDirectory(Path.Combine(mixedDir, "ai"));
            string mixedExe = Path.Combine(mixedDir, "Renamer.exe");
            string userPhoto = Path.Combine(mixedDir, "vacances.jpg");
            File.WriteAllText(mixedExe, "EXE");
            File.WriteAllText(Path.Combine(mixedDir, "ai", "model.gguf"), "MODEL");
            File.WriteAllText(userPhoto, "PHOTO");

            uninstaller.ExecuteCompleteUninstall(ai, mixedExe, launchPostExitCleanup: false);
            AssertTrue(File.Exists(userPhoto) && Directory.Exists(mixedDir), "Un dossier contenant des photos personnelles ne doit pas être supprimé");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void TestSetupPayloadExtraction()
    {
        string tempDir = CreateTempDir();
        try
        {
            string fakeSetup = Path.Combine(tempDir, "FakeSetup.exe");
            string extractWithAi = Path.Combine(tempDir, "out_full");
            string extractNoAi = Path.Combine(tempDir, "out_noai");

            using (var fs = new FileStream(fakeSetup, FileMode.Create, FileAccess.ReadWrite))
            {
                fs.Write("MZ_STUB_BYTES"u8);
                long offset = fs.Position;
                using (var zipMs = new MemoryStream())
                {
                    using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var e1 = zip.CreateEntry("Renamer.exe");
                        using (var s1 = e1.Open()) s1.Write("EXE_DATA"u8);

                        var e2 = zip.CreateEntry("ai/llama-server.exe");
                        using (var s2 = e2.Open()) s2.Write("LLAMA_DATA"u8);

                        var e3 = zip.CreateEntry("ai/model.gguf");
                        using (var s3 = e3.Open()) s3.Write("GGUF_DATA"u8);
                    }
                    zipMs.Position = 0;
                    zipMs.CopyTo(fs);
                }
                long len = fs.Position - offset;
                Span<byte> trailer = stackalloc byte[24];
                BinaryPrimitives.WriteInt64LittleEndian(trailer[..8], offset);
                BinaryPrimitives.WriteInt64LittleEndian(trailer[8..16], len);
                "RENAMR01"u8.CopyTo(trailer[16..]);
                fs.Write(trailer);
            }

            AssertTrue(SetupPayloadReader.HasEmbeddedPayload(fakeSetup, out _, out _), "Payload overlay non détecté");
            AssertTrue(SetupPayloadReader.HasEmbeddedAiPayload(fakeSetup), "AI bundle devrait être détecté");

            string lightSetup = Path.Combine(tempDir, "LightSetup.exe");
            using (var fs = new FileStream(lightSetup, FileMode.Create, FileAccess.ReadWrite))
            {
                fs.Write("MZ_STUB_BYTES"u8);
                long offset = fs.Position;
                using (var zipMs = new MemoryStream())
                {
                    using (var zip = new ZipArchive(zipMs, ZipArchiveMode.Create, leaveOpen: true))
                    {
                        var e1 = zip.CreateEntry("Renamer.exe");
                        using (var s1 = e1.Open()) s1.Write("EXE_DATA"u8);
                    }
                    zipMs.Position = 0;
                    zipMs.CopyTo(fs);
                }
                long len = fs.Position - offset;
                Span<byte> trailer = stackalloc byte[24];
                BinaryPrimitives.WriteInt64LittleEndian(trailer[..8], offset);
                BinaryPrimitives.WriteInt64LittleEndian(trailer[8..16], len);
                "RENAMR01"u8.CopyTo(trailer[16..]);
                fs.Write(trailer);
            }
            AssertTrue(!SetupPayloadReader.HasEmbeddedAiPayload(lightSetup), "Setup léger ne doit pas signaler d'AI embarquée");

            SetupPayloadReader.ExtractPayloadAsync(fakeSetup, extractWithAi, includeAiModels: true, null, CancellationToken.None).GetAwaiter().GetResult();
            AssertTrue(File.Exists(Path.Combine(extractWithAi, "Renamer.exe")), "Renamer.exe non extrait");
            AssertTrue(File.Exists(Path.Combine(extractWithAi, "ai", "model.gguf")), "Modèle AI non extrait");

            SetupPayloadReader.ExtractPayloadAsync(fakeSetup, extractNoAi, includeAiModels: false, null, CancellationToken.None).GetAwaiter().GetResult();
            AssertTrue(File.Exists(Path.Combine(extractNoAi, "Renamer.exe")), "App sans AI non extraite");
            AssertTrue(!Directory.Exists(Path.Combine(extractNoAi, "ai")), "Le dossier ai ne devait pas être extrait avec includeAiModels=false");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestGitHubUpdateService()
    {
        AssertTrue(
            GitHubUpdateService.LatestReleaseApiUrl == "https://api.github.com/repos/julo1847/Renamer/releases/latest",
            "URL API GitHub incorrecte");
        AssertTrue(
            SetupAsm::Renamer.Services.GitHubUpdateService.LatestReleaseApiUrl == GitHubUpdateService.LatestReleaseApiUrl,
            "Renamer.Setup doit partager la même URL GitHub Releases");

        AssertTrue(GitHubUpdateService.IsNewerVersion(new Version(1, 0, 1), new Version(1, 0, 0, 0)), "1.0.1 doit être > 1.0.0.0");
        AssertTrue(!GitHubUpdateService.IsNewerVersion(new Version(1, 0, 0), new Version(1, 0, 0, 0)), "1.0.0 ne doit pas être > 1.0.0.0");

        byte[] fakeNewExe = new byte[128];
        fakeNewExe[0] = (byte)'M';
        fakeNewExe[1] = (byte)'Z';
        fakeNewExe[2] = 0x90;
        string expectedHash = Convert.ToHexString(SHA256.HashData(fakeNewExe)).ToLowerInvariant();

        string jsonValid = $$"""
        {
          "tag_name": "v1.2.3",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "Renamer-Setup.exe",
              "browser_download_url": "https://github.com/julo1847/Renamer/releases/download/v1.2.3/Renamer-Setup.exe",
              "size": 140000000
            },
            {
              "name": "Renamer.exe",
              "browser_download_url": "https://github.com/julo1847/Renamer/releases/download/v1.2.3/Renamer.exe",
              "size": 71000000,
              "digest": "sha256:{{expectedHash}}"
            }
          ]
        }
        """;

        ReleaseAssetInfo? parsed = GitHubUpdateService.ParseLatestReleaseJson(jsonValid);
        AssertTrue(parsed is not null, "ParseLatestReleaseJson a échoué sur un JSON valide");
        AssertTrue(parsed!.Version == new Version(1, 2, 3), $"Version attendue 1.2.3, obtenu {parsed.Version}");
        AssertTrue(string.Equals(parsed.Sha256Hex, expectedHash, StringComparison.OrdinalIgnoreCase), "SHA256 non extrait");
        AssertTrue(GitHubUpdateService.ParseLatestReleaseJson("""{"tag_name":"v1.2.3","draft":true,"assets":[]}""") is null, "Draft ignoré attendu");

        string dir = CreateTempDir();
        try
        {
            string exePath = Path.Combine(dir, "Renamer.exe");
            string stagedPath = exePath + ".update";
            string aiDir = Path.Combine(dir, "ai");
            string modelFile = Path.Combine(aiDir, "keep-model.gguf");
            Directory.CreateDirectory(aiDir);
            File.WriteAllText(modelFile, "KEEP_AI_DATA");
            File.WriteAllBytes(exePath, [(byte)'M', (byte)'Z', 1, 2]);
            File.WriteAllBytes(stagedPath, fakeNewExe);

            GitHubUpdateService.VerifyExecutableFile(stagedPath, expectedHash, minimumBytes: 64);

            bool rejectedBadHash = false;
            try { GitHubUpdateService.VerifyExecutableFile(stagedPath, new string('0', 64), minimumBytes: 64); }
            catch (InvalidDataException) { rejectedBadHash = true; }
            AssertTrue(rejectedBadHash, "Un mauvais SHA256 doit être rejeté");

            GitHubUpdateService.ApplySelfUpdateAndRelaunch(exePath, stagedPath, relaunchUpdatedApp: false, schedulePostExitCleanup: false);
            AssertTrue(File.Exists(exePath) && File.ReadAllBytes(exePath).SequenceEqual(fakeNewExe), "Swap EXE échoué");
            AssertTrue(File.Exists(modelFile) && File.ReadAllText(modelFile) == "KEEP_AI_DATA", "Le dossier ai\\ doit être préservé lors d'une MAJ");
            AssertTrue(!File.Exists(stagedPath), "Le fichier .update doit être consommé");
        }
        finally
        {
            GitHubUpdateService.CleanupStaleUpdateArtifacts(dir);
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestWpfWindowAndFolderScan()
    {
        string dir = CreateTempDir();
        Exception? captured = null;
        var app = new Renamer.App();
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            captured = e.Exception;
            e.Handled = true;
        };

        var win = new Renamer.MainWindow();
        try
        {
            string p1 = Path.Combine(dir, "IMG_0001.png");
            var wb = new WriteableBitmap(32, 32, 96, 96, PixelFormats.Bgr32, null);
            using (var fs = File.Create(p1))
            {
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(wb));
                enc.Save(fs);
            }

            win.WindowStyle = System.Windows.WindowStyle.None;
            win.ShowInTaskbar = false;
            win.Opacity = 0;
            win.Show();

            var vm = (Renamer.ViewModels.MainViewModel)win.DataContext;
            var frame = new System.Windows.Threading.DispatcherFrame();
            var loadTask = vm.LoadFolderAsync(dir);
            _ = loadTask.ContinueWith(_ => app.Dispatcher.InvokeAsync(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            loadTask.GetAwaiter().GetResult();

            win.UpdateLayout();
            app.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            AssertTrue(vm.MediaItems.Count == 1 && vm.ReadyCount == 1, "Media scan UI incorrect");
            AssertTrue(vm.IsIdle, "IsIdle doit être vrai au repos");
            vm.NewFolderName = "Pêche, Famille";
            vm.CreateSubfolderCommand.Execute(null);
            AssertTrue(vm.Options.SortIntoFolders, "SortIntoFolders doit s'activer à la création d'un dossier");
            AssertTrue(vm.TargetFolders.Count == 2 && Directory.Exists(Path.Combine(dir, "Pêche")) && Directory.Exists(Path.Combine(dir, "Famille")), "Sous-dossiers UI non créés");
            AssertTrue(win.Title.Contains("Renamer", StringComparison.Ordinal), $"Titre incorrect: {win.Title}");
            AssertTrue(vm.UpdateButtonLabel.Contains("MAJ", StringComparison.Ordinal), $"Bouton MAJ attendu: {vm.UpdateButtonLabel}");
            AssertTrue(captured is null, $"Exception UI détectée : {captured?.Message}");

            AssertTrue(SetupMainWindow.BuildInstallTargetPath(@"C:\Apps\Renamer") == @"C:\Apps\Renamer", "Ne doit pas doubler \\Renamer\\Renamer");
            AssertTrue(SetupMainWindow.BuildInstallTargetPath(@"C:\Apps") == @"C:\Apps\Renamer", "Doit ajouter \\Renamer");

            var setupWin = new SetupMainWindow();
            try
            {
                setupWin.WindowStyle = System.Windows.WindowStyle.None;
                setupWin.ShowInTaskbar = false;
                setupWin.Opacity = 0;
                setupWin.Show();
                setupWin.UpdateLayout();
                var expectedRec = AiModelCatalog.BuildDisplayPresetsForCurrentPc().Recommended;
                AssertTrue(setupWin.AiChoices.Count == 5, $"5 choix IA attendus dans Setup, obtenu {setupWin.AiChoices.Count}");
                AssertTrue(setupWin.SelectedAiChoice.Id == expectedRec.Id, $"Setup doit pré-sélectionner le modèle recommandé ({expectedRec.Id}), obtenu {setupWin.SelectedAiChoice.Id}");
                AssertTrue(
                    setupWin.SizeToContent == System.Windows.SizeToContent.Height && setupWin.ActualHeight >= 480,
                    $"Fenêtre Setup doit s'auto-adapter en hauteur sans couper le bas (SizeToContent={setupWin.SizeToContent}, ActualHeight={setupWin.ActualHeight})");
            }
            finally
            {
                setupWin.Close();
            }
        }
        finally
        {
            win.Close();
            Directory.Delete(dir, recursive: true);
        }
    }

    private static void TestLiveLocalAi()
    {
        string sampleImg = @"C:\Users\jules\.gemini\antigravity\brain\22147cb9-01be-44bd-aa09-86bfcc8db320\.user_uploaded\media_1795785261939.jpg";
        AssertTrue(File.Exists(sampleImg), "Image de test introuvable");

        using var ai = new LocalAiService();
        var preset = LocalAiService.Presets[0];
        var progress = new Progress<(int Percent, string Message)>(p => Console.WriteLine($"  [AI] {p.Message}"));

        ai.EnsureInstalledAsync(preset, progress, CancellationToken.None).GetAwaiter().GetResult();
        ai.EnsureServerRunningAsync(preset, progress, CancellationToken.None).GetAwaiter().GetResult();

        var item = new MediaItem
        {
            SourcePath = sampleImg,
            OriginalFileName = Path.GetFileName(sampleImg),
            Extension = ".jpg",
            MediaKind = MediaKind.Photo
        };

        string slug = ai.DescribeMediaAsSlugAsync(item, null, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"  [AI Output] slug='{slug}'");
        AssertTrue(!string.IsNullOrWhiteSpace(slug), "Slug vide");

        var routed = ai.ClassifyAndDescribeMediaAsync(item, ["Pêche", "Famille", "Chasse"], null, CancellationToken.None).GetAwaiter().GetResult();
        Console.WriteLine($"  [AI Routed] folder='{routed.TargetFolder ?? "(racine)"}', slug='{routed.Slug}'");
        AssertTrue(!string.IsNullOrWhiteSpace(routed.Slug), "Slug routé vide");

        ai.StopServer();
        AssertTrue(System.Diagnostics.Process.GetProcessesByName("llama-server").Length == 0, "llama-server.exe toujours actif");
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), "RenamerTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
