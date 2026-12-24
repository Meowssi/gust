# Gust

Fan and lighting control for Windows PCs, in one window: motherboard fans, graphics card fans and USB fan controllers.

Its one rule: **when anything goes wrong, every fan Gust controls goes to 100%.**

![The Overview page in the Glass Dark theme: CPU and graphics card temperatures, average fan speed and the four speed buttons](docs/images/dashboard.png)

*Pictures on this page are Gust AI with made-up readings.*

## Two builds

Both come from the same code.

- **Gust** (`Gust.exe`): runs on your PC alone. It goes online only when you click **Check for updates** or **Update now**.
- **Gust AI** (`Gust-AI.exe`): everything above, plus a 3D view of your case and **Build my case with AI**. You paste your parts list, and Claude describes your case so Gust can draw it. It uses your own Anthropic API key, and each build is charged to it. Only your list (web links removed) and Gust's fixed instructions are sent, only when you press the button. The key stays on your PC, encrypted for your Windows account.

## What it controls

| Hardware | Speed | Lighting |
| --- | --- | --- |
| Motherboard fan headers | Yes, the ones you hand over | No |
| Graphics card fans (NVIDIA, AMD) | Yes, the ones you hand over | No |
| Thermaltake Riing Quad, Trio and Plus controllers | Yes | Yes |
| Corsair, NZXT, Lian Li and other USB controllers | Not yet | Not yet |

Tested on one PC: Riing Quad (`264A:2260`, `264A:2261`) fully; motherboard and graphics card fan speed only by a direct write test (MSI board, NVIDIA card). Everything else is untried, and the window marks an untested controller as "untested". Controller USB ids Gust looks for: Quad `264A:2260`-`2270` and `232B`, Trio `2135`-`2145`, Plus `1FA5`-`1FB5`.

## What it does

- **Groups** such as Case fans, Pump and Graphics card. Fans you hand over join one.
- **One speed choice** for every fan Gust controls: Quiet, Normal, Cool or Full. The first three speed up as the CPU or graphics card gets hotter. A pump stays at 100%.
- **Lighting** for all fans, a group or one fan: effect, colour, brightness and speed.
- **Temperatures and history:** live readings, a 24-hour graph and a daily temperature log that opens in Excel.
- **Setup wizard** for what Gust found, your pump, and which fans it may control.
- **Four themes:** Mac Light, Mac Dark, Glass Light, Glass Dark.
- **Warns you** when another fan app (MSI Afterburner, FanControl, Armoury Crate, MSI Center and similar) may fight it.

![The Fans page in the Mac Light theme: fans listed by group with their speeds, and motherboard fans you can hand over](docs/images/fans.png)

![The Case in 3D page (Gust AI only): fans shown where they sit in the case, with speed and lighting controls](docs/images/case-3d.png)

## Install

You need Windows 10 or 11 (64-bit), the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64) and admin rights once.

Get a zip from the [Releases page](https://github.com/Meowssi/gust/releases) and unzip it. From 2.1.0 every release has both builds: `Gust-v….zip` and `Gust-AI-v….zip` (for an older one, [build Gust AI yourself](#build-it-yourself)). Then, in PowerShell **as administrator**, in that folder:

```
.\Gust.exe --install
```

(`.\Gust-AI.exe --install` for the AI build. Either installs over the other and keeps your settings.)

- Use a Windows account that is itself an administrator. Typing another account's password starts Gust with Windows for that account, not yours.
- Gust is not code-signed, so Windows SmartScreen may warn you.
- It adds the PawnIO driver with `winget` if missing. CPU temperature and motherboard fans need it.
- It closes Thermaltake's TT RGB PLUS and turns off its startup task, because both cannot drive the controllers at once.

**Update:** from 2.1.0, press **Check for updates** at the bottom of the Settings page, then **Update now**.

- Windows asks permission once. Gust closes for a few seconds and the fans run at full speed meanwhile.
- Only releases signed by Gust's author are installed. A new version that does not come up properly is undone.
- Checking asks GitHub for the list of releases and sends nothing about your PC. GitHub sees your IP address, as with any web page.
- Nothing is checked unless you click. You need a Windows account that is itself an administrator.

From an older version, run the install command above with the new file once.

**Uninstall:**

```
& "C:\Program Files\Gust\Gust.exe" --uninstall
```

Every fan goes to 100% first. Thermaltake's startup task is turned back on if Gust turned it off. Motherboard and graphics card fans that Gust controlled stay at 100% until you restart the PC. Settings and logs in `C:\ProgramData\Gust` stay until you delete them.

## How it keeps you safe

A background service starts at boot and runs the fans. The tray app is the window, runs without admin rights, and sets every fan to 100% itself if the service stops protecting.

- Fans go to 100% at start and wake, when a temperature is missing or stale, when a controller stops answering or is unplugged, at an emergency temperature, and when the service stops, crashes or hangs.
- Motherboard and graphics card fans are **never written** unless you hand them over, not even by a safety write. Once handed over, they get every safety rule.
- Pumps never go below 70%. Other fans never go below 30%, or the fan's own higher minimum.
- Gust asks before a click would undo your setup: a fan's place in the 3D case, the AI case model, or colours you gave one fan or group.
- Handing a fan back asks first. If Gust restarted since you handed it over, restart the PC to be sure it follows its own curve again.

## Known limits

- Two graphics cards of the same brand are told apart by order only, so their settings can swap.
- AIO coolant sensors that report over USB are not read.
- Reading drive temperatures can keep a spinning hard drive awake.
- In the 3D view, only the Lian Li O11 Vision layout was checked against the maker's figures.
- No button that lights up a fan for you. In the 3D view, "Which fan is which?" explains how to find one by lighting it yourself (Thermaltake fans only).

## What Gust never does

No telemetry, automatic update checks or accounts. No voice, music sync, game integrations, LCD screens, per-LED designer or firmware updates.

## Helping test

Open an [issue](https://github.com/Meowssi/gust/issues) with your parts (controllers, motherboard, graphics card), what you did and what happened, and attach the logs:

- `C:\ProgramData\Gust\logs` (service and temperatures)
- `%LOCALAPPDATA%\Gust\logs` (window)

Logs are kept 7 days. If anything ever feels unsafe, uninstall.

## Build it yourself

With the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```
dotnet test Gust.slnx
dotnet publish src/Gust -c Release -o publish
dotnet publish src/Gust -c Release -p:GustAi=true -o publish/ai
```

`dotnet run --project tools/Gust.Probe -c Release -- list` shows the controllers found, without writing to them. Hardware findings are in [docs/hardware-notes.md](docs/hardware-notes.md).

## Credits and license

Protocol facts were learned from [MoshiMoshi0/TTController](https://github.com/MoshiMoshi0/TTController) (MIT). The window font is [Inter](https://github.com/rsms/inter) (SIL Open Font License). Temperatures come from [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL-2.0). Gust AI uses the [Anthropic C# SDK](https://github.com/anthropics/anthropic-sdk-csharp) (Apache-2.0), [three.js](https://github.com/mrdoob/three.js) (MIT) and Microsoft's WebView2. No code from GPL projects is used. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Gust is not made by or affiliated with Thermaltake or any other hardware maker. Their names and products are their trademarks.

[MIT](LICENSE).
