<!-- README.md -->
# Renamer

Renommeur Windows de photos et vidéos avec aperçu et IA vision locale.

## Télécharger

Dernière version dans **[Releases](https://github.com/julo1847/Renamer/releases/latest)** :
- `Renamer-Setup.exe` — installateur léger avec choix/recommandation auto du modèle IA (`SmolVLM2 500M`, `Qwen3-VL 2B`, `Qwen3.5 4B`, `Qwen3.5 9B`).
- `Renamer.exe` — exécutable autonome (`win-x64`).

## Build

```powershell
dotnet run --project tests\Renamer.Tests\Renamer.Tests.csproj -c Release
dotnet publish src\Renamer\Renamer.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o dist
dotnet publish src\Renamer.Setup\Renamer.Setup.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o dist\stub
dotnet run --project tools\PackSetup\PackSetup.csproj -c Release -- dist\stub\Renamer-Setup.exe dist\Renamer.exe --light dist\Renamer-Setup.exe
```
