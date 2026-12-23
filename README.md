# Trackist Stremio Auto-Select

A small, silent Windows 11 helper for the Trackist + Stremio desktop workflow. When Stremio shows a stream-results screen, it can automatically pick the **first result from a provider you explicitly allow**.

It does this using Windows UI Automation (accessibility APIs). It does **not** modify Trackist or Stremio, inject code, read pixels/OCR, or click screen coordinates.

> **Not affiliated with Stremio or Trackist.**

## Responsible use

- This tool is a local accessibility/automation helper. It does not host, download, scrape, or provide any content, and it does not include or promote any provider.
- **No provider is enabled by default.** The app does nothing until you add provider names you choose and are authorized to use.
- You are responsible for how you use this tool and for complying with applicable laws, copyright rules, and the terms of any services or providers you use.
- The project is provided as-is (see [License](#license)).

## What it does

- Watches for the Stremio desktop window (`stremio-shell-ng`).
- When a Stremio **Streams** results screen is visible, reads the accessible provider/result list.
- Waits until the results look stable (to reduce picking from a partially loaded list).
- Selects the first eligible stream result from your `AllowedProviders` list using UI Automation `InvokePattern`.
- Runs silently in the background and writes local logs.

## Safety behavior

- `AllowedProviders` is empty by default. **Nothing is selected until you configure it.**
- Provider names are matched exactly (case-insensitive, after trimming) against the provider names Stremio exposes.
- Only accessible `Link` controls with a Stremio player URL are considered stream results.
- If a visible Stremio player/playback control is detected, selection is paused.
- The first eligible result in UI Automation tree order is selected, once per continuous result view.
- The result list must stay unchanged for `ResultsSettleSeconds` before selection, and the target is re-checked immediately before clicking.
- If the list is not accessible/identifiable, times out, changes, is missing a configured provider group (when multiple are configured), or the target cannot be invoked safely, the helper leaves Stremio untouched.
- No coordinate clicking, OCR, code injection, or Stremio modification.

## Requirements

- Windows 11
- Stremio desktop app
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download) to run the published helper
- .NET 10 SDK only if you want to build it yourself (`Install.ps1` can build/publish it for you)

## Quick setup (recommended)

1. Download/clone this folder.
2. Open PowerShell in the project folder and run:

   ```powershell
   .\Install.ps1
   ```

   What this does:
   - publishes/builds the helper
   - installs it to `%LOCALAPPDATA%\Trackist\StremioAutoSelect\app`
   - creates `%LOCALAPPDATA%\Trackist\StremioAutoSelect\settings.json` (if missing)
   - adds a per-user Windows sign-in entry so it starts automatically

3. Open `%LOCALAPPDATA%\Trackist\StremioAutoSelect\settings.json` and set the exact provider name(s) you want to allow (the name must match what Stremio shows):

   ```json
   {
     "AllowedProviders": ["Your provider name here"],
     "TimeoutSeconds": 45,
     "ResultsSettleSeconds": 1,
     "PollIntervalMilliseconds": 200
   }
   ```

4. Start the helper (or sign out/in). To start it now:

   ```powershell
   Start-Process "$env:LOCALAPPDATA\Trackist\StremioAutoSelect\app\Trackist.StremioAutoSelect.exe"
   ```

## Settings

Settings file: `%LOCALAPPDATA%\Trackist\StremioAutoSelect\settings.json`

| Setting | Default | Allowed | What it does |
|---|---:|---:|---|
| `AllowedProviders` | `[]` | array of names | Exact provider names to auto-select from. Empty = disabled (safe default). |
| `TimeoutSeconds` | `45` | 5-600 | How long to wait for a stable/identifiable list before giving up. |
| `ResultsSettleSeconds` | `3` | 1-30 | How long the results must remain unchanged before selecting. Lower = faster, higher = safer. |
| `PollIntervalMilliseconds` | `500` | 100-5000 | How often the helper checks Stremio. |

**Provider name tip:** the name must match the provider group name shown by Stremio exactly (matching is case-insensitive). If it doesn’t match, the helper will log that no eligible result was found.

**Settings reload:** the helper reloads `settings.json` automatically after you save it (no restart needed). If you prefer, you can still restart it manually.

## Is it running?

There is no tray icon. To confirm it’s running:

- Task Manager → look for `Trackist.StremioAutoSelect.exe`
- Check logs: `%LOCALAPPDATA%\Trackist\StremioAutoSelect\logs\`

To restart it manually:

```powershell
Stop-Process -Name Trackist.StremioAutoSelect -ErrorAction SilentlyContinue
Start-Process "$env:LOCALAPPDATA\Trackist\StremioAutoSelect\app\Trackist.StremioAutoSelect.exe"
```

## Logs

Daily logs are written to:

```text
%LOCALAPPDATA%\Trackist\StremioAutoSelect\logs
```

Logs include diagnostic events (start/stop, detection, selection, reasons). They do **not** include stream URLs or media titles.

## Troubleshooting

- **It exits right away / “Settings file not found”**: run `Install.ps1`, or copy `settings.example.json` to `%LOCALAPPDATA%\Trackist\StremioAutoSelect\settings.json`.
- **It says “No providers are configured”**: add the exact provider name to `AllowedProviders` in `settings.json`.
- **It doesn’t pick anything**: confirm the provider name matches exactly, Stremio is showing the Streams list, and check the latest log for the reason. If the list keeps changing, increase `ResultsSettleSeconds`.
- **It feels slow**: lower `ResultsSettleSeconds` (e.g. `1`) and/or `PollIntervalMilliseconds` (e.g. `200`). Lower settle time is faster but can pick before a slow provider finishes loading.
- **I changed settings but nothing happened**: save the file; the app should reload settings automatically. If you’re running an old version, restart it.

## Uninstall

Run:

```powershell
.\Uninstall.ps1
```

This removes the sign-in entry and installed app binaries. Settings and logs are kept.

To remove settings and logs too:

```powershell
.\Uninstall.ps1 -RemoveSettingsAndLogs
```

## How it detects Stremio (technical note)

<details>
<summary>Verified UI Automation details</summary>

The Stremio desktop window was inspected on Windows 11 with a movie stream-results view open. The accessibility tree exposed:

- A `Group` named **Streams**
- A provider `Group` (for example, the name shown for your chosen provider)
- Individual stream results as `Link` controls with readable labels and `https://web.stremio.com/#/player/...` values

The helper requires the `Streams` group, provider group, a Stremio player URL, and UI Automation `InvokePattern` on the selected link. If any of these checks fail, it logs the reason and leaves Stremio untouched.

The observed screen did not expose a verified “all providers finished loading” signal. The settle wait (`ResultsSettleSeconds`) is a bounded stability check, not a guarantee that a provider will never return a later result.
</details>

## License

MIT License. See [LICENSE](LICENSE).
