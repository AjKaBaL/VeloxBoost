# VeloxBoost

*[Versão em português](README.pt-BR.md)*

A lightweight, no-nonsense game optimizer for Windows 10/11, written in C# / WPF (.NET 10).
No news feed, ads, login or telemetry, and nothing keeps running in the background: close the window and it is gone.
The framework-dependent `.exe` is about 400 KB and opens instantly.

Every change can be undone, one by one or all at once, and the switches always show the real state read from the system.

> The interface is in Brazilian Portuguese by default, with English available. The first time it opens it asks which
> language to use (Portuguese comes selected), and you can switch any time with the language button in the side menu.

## Download

Get the latest `.exe` from the [Releases](https://github.com/AjKaBaL/VeloxBoost/releases/latest) page:

- `VeloxBoost.exe` (~60 MB): standalone, runs on any Windows 10/11 x64 without installing anything.
- `VeloxBoost-small.exe` (~0.4 MB): needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). If it is missing, Windows shows a message with the download link.

There is no installer: just run the `.exe`.

## How to use

1. Run `VeloxBoost.exe` (or build it yourself, see [Building](#building)). It asks for administrator rights because it changes the registry and Windows settings.
2. On the first optimization it offers to create a **System Restore point**. Say **Yes**.
3. Click **OTIMIZAR AGORA** (optimize now), or turn the switches on one by one.
4. Restart the PC so every change takes effect.

## What each page does

| Page | Settings |
|---|---|
| **Início** (Home) | Live CPU and RAM, and the one-click button (applies the recommended settings, cleans temp files, frees standby memory and flushes the DNS cache) |
| **Sistema & FPS** | Game priority (MMCSS), Game DVR off, Game Mode, 1:1 mouse, foreground priority (0x26). GPU: windowed-game optimizations and HAGS. Debloat: telemetry, hibernation, transparency and animations |
| **Energia** (Power) | Hidden Ultimate Performance plan (no USB/PCIe power saving), plan list, and a warning when a vendor app (Armoury Crate, MSI Center…) may switch the plan on its own |
| **Rede (Ping)** (Network) | Nagle off, no multimedia network throttling, network adapter power saving (EEE/Green Ethernet) off, Windows Update not uploading to other PCs, DNS (Automatic / Cloudflare / Google), flush DNS, renew IP, reset Winsock and a ping test |
| **Programas** (Programs) | Close the programs using the most memory, turn startup items on/off (like Task Manager, with an anti-cheat warning), switch vendor services (ASUS, MSI, Lenovo, HP…) from Automatic to Manual, and high priority per game |
| **Limpeza & Backup** (Cleanup) | Analyze/clean temp files, error reports, shader cache and Prefetch, free standby memory, restore point, backup folder, **Restore Windows defaults** and a history of everything that was done |

## How to undo

- **One setting:** turn its switch off. The value goes back to what it was before.
- **Everything:** on Limpeza & Backup, click **Restaurar padrões do Windows** (restore Windows defaults).
- **Plan B:** the Windows restore point, or the `.reg` files in `C:\ProgramData\VeloxBoost\Backups`
  (double-click one to import it again).

The original values are stored in `C:\ProgramData\VeloxBoost\state.json`.

## Limitations

- No optimizer creates FPS out of nothing. These settings reduce stutters and delays caused by Windows; maximum FPS still depends on the GPU, the CPU and the game settings.
- Nagle only affects games that use TCP. Most shooters use UDP.
- Changing DNS does not change in-match ping.
- Shader cache and Prefetch cleaning start unchecked, because clearing them makes games and programs slower the first time they open.

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows (x64).

Small `.exe` (needs the .NET 10 Desktop Runtime on the PC):

```powershell
dotnet publish src\VeloxBoost -c Release -p:PublishSingleFile=true -o publish
```

Standalone `.exe` (~60 MB, runs on any Windows 10/11 x64 without installing anything):

```powershell
dotnet publish src\VeloxBoost -c Release -p:PublishSingleFile=true -p:SelfContained=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish\completo
```

## Project layout

```
src\VeloxBoost\             WPF app (.NET 10)
  Services\                 ProcessRunner, Reg, BackupService, OptimizerService, PowerService,
                            NetworkService, CleanerService, VendorServices, SystemServices (CPU, RAM, standby list),
                            Lang (Portuguese / English texts)
  Native\NativeMethods.cs   Windows API calls
  Models\Models.cs          Tweak and CleanTarget
  Themes\Styles.xaml        dark theme
  MainWindow.xaml(.cs)      user interface
  LanguageWindow.xaml(.cs)  language choice on first run
tests\SmokeTest\            read-only test (changes nothing)
tests\RoundTrip\            round-trip test: really applies everything, undoes it and compares (needs admin)
tools\make-icon.ps1         generates the icon
```

## Tests

None of them shows a window on screen. Set `$env:VELOX_LANG="en"` before the screenshot test to capture the English interface.

Read-only smoke test:

```powershell
dotnet run --project tests\SmokeTest -c Release
```

Screenshot test (opens the app off-screen, without focus or taskbar icon, saves a PNG of each page to `snap\` and closes):

```powershell
dotnet build src\VeloxBoost -c TestBuild -p:TestBuild=true; $env:VELOX_SNAPSHOT_DIR="$PWD\snap"; Start-Process (Get-ChildItem src\VeloxBoost\bin\TestBuild -Recurse -Filter VeloxBoost.exe)[0].FullName -Wait
```

Round-trip test (CHANGES the PC and then undoes it; asks for admin):

```powershell
dotnet build tests\RoundTrip -c Release; Start-Process (Get-ChildItem tests\RoundTrip\bin -Recurse -Filter RoundTrip.exe)[0].FullName -ArgumentList "$PWD\roundtrip-relatorio.txt" -Verb RunAs -WindowStyle Hidden -Wait
```

## Adapting it

If you build your own version, these rules are what keep it trustworthy:

- **Back up before writing.** Every registry change goes through `BackupService.TrackAsync`, which saves the original value (including "did not exist") before anything is written.
- **Show the real state.** Each switch reads the system when the page opens; never store "on/off" only in the app.
- **Undo per setting**, plus one "restore everything" path. Run the round-trip test after adding a tweak: it must end with "tudo igual ao antes" (everything as before).
- **Be honest in the text.** Say what really changes and warn about side effects (restart needed, internet drops for a few seconds, and so on). No FPS promises.
- **Nothing hidden.** No service, scheduled task or autostart of its own.
- **Both languages in one place.** Every text is written as `L.T("português", "English")` in code, or `{l:T 'português', 'English'}` in XAML (see `Services\Lang.cs`).

## Credits

A personal project by AjKaBaL, shared to help anyone who had a similar idea. Licensed under the [MIT License](LICENSE).
