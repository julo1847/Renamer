<!-- README.md -->
# Renamer

Application Windows (`.exe`) de renommage de photos et vidéos avec aperçu intégré et IA locale, livrée avec son installateur léger (`Renamer-Setup.exe`) et désinstallation complète sans traces.

## Mise à jour automatique via GitHub Releases (`julo1847/Renamer`)

- **`Renamer-Setup.exe` (~137 Mio)** vérifie automatiquement `https://api.github.com/repos/julo1847/Renamer/releases/latest` à l'installation : si une version plus récente de `Renamer.exe` est publiée sur GitHub, l'installateur la télécharge (avec vérification `MZ` + `SHA-256`) sans avoir besoin de redistribuer un nouveau `Renamer-Setup.exe`. Hors-ligne ou avant la première release, il installe la version embarquée.
- **`Renamer.exe`** affiche un bouton **MAJ** en haut à droite pour vérifier/installer la dernière version en un clic sans toucher aux modèles IA locaux ni aux photos.
- **Publier une nouvelle version** : créer une release sur `https://github.com/julo1847/Renamer/releases/new` avec le tag `v1.0.1` et joindre `dist\Renamer.exe` (ou pousser un tag `git tag v1.0.1 && git push origin v1.0.1` pour déclencher `.github/workflows/release.yml`).

## Fichiers générés (`dist\`)

- `dist\Renamer-Setup.exe` — **Installateur léger (~137 Mio)** (installe `Renamer.exe` + raccourcis Bureau / Menu Démarrer et laisse choisir directement le modèle IA adapté au PC : `Qwen3-VL 2B`, `SmolVLM2 500M`, `Qwen3.5 4B`, `Qwen3.5 9B`, ou téléchargement ultérieur).
- `dist\Renamer.exe` — Application autonome directe (`win-x64`).

## Désinstallation sans traces

Dans l'application, cliquer sur **Supprimer l'app + modèles** : arrête le moteur IA local, supprime tous les modèles GGUF, l'exécutable, le dossier d'installation, les raccourcis Bureau / Menu Démarrer, `AppData\Local\Renamer` ainsi que le cache `.net` temporaire.

## Compilation, tests & empaquetage

```powershell
dotnet run --project tests\Renamer.Tests\Renamer.Tests.csproj -c Release
dotnet publish src\Renamer\Renamer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o dist
dotnet publish src\Renamer.Setup\Renamer.Setup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o dist\stub
dotnet run --project tools\PackSetup\PackSetup.csproj -c Release -- dist\stub\Renamer-Setup.exe dist\Renamer.exe --light dist\Renamer-Setup.exe
```
