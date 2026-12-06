# EventTriage guide

The full reference: every feature, the command line, health thresholds, permissions, writing rules, building and
testing. For the short version, see the [README](../README.md).

## Features

- **Collects events** with `EventLogReader` and structured XPath queries, newest first, on a background thread
  with a progress indicator and Cancel (Esc). Time window: last 1 hour, 24 hours (default), since last boot, 7 days,
  30 days, or a custom range of whole days (pick **Custom range...** and choose From and To dates).
  - System and Application: level 1 (Critical) and 2 (Error), **plus** any event ID a rule targets at any level
    (WHEA 19, DNS Client 1014, disk 153 and similar are logged as Warnings, but you still want to see them).
  - Security: only the event IDs the rules ask for (4625, 4740 by default), since those are Audit Failure / Info.
  - Any other log a rule names (Wi-Fi drops from `WLAN-AutoConfig/Operational`, slow boots from
    `Diagnostics-Performance/Operational`): only the event IDs the rules ask for. A log that doesn't exist on that
    PC (no Wi-Fi log on a server) is skipped quietly.
  - Timeline markers (boots, shutdowns, restarts and who asked for them, sleep, installed updates, driver and service
    installs) are asked for by provider and ID. They feed the timeline only and never count as issues.
- **Groups by source**: count, most recent occurrence, highest level, and category badges. Expand a group to see
  each event (time, ID, level, flag, short message). Click an event for the full message and indented XML.
- **Flags known culprits** from `rules.json` with a category badge, severity, plain-English explanation and
  extracted details (for 4625: account, logon type and source IP).
- **At a glance**: the window opens on **Overview**: a big green, amber or red status with one line under it, then a
  card per problem (findings and health checks that aren't fine), each with an icon, a headline and the first step
  of the fix. Click a card for the full explanation and fix. The areas with events are listed under "In the event
  logs"; click one to see only those events (the Events tab says which filter is on, with **Show all** to clear it).
  While a scan runs, the Overview lists each step as it finishes. With nothing to fix it says so in a green panel.
  An **activity strip** shows when things happened: a bar per hour (or per day for longer windows), red or amber
  when a flagged event is in it, with dots for crashes, boots and installed updates; hover a bar for the detail, and
  click it to see just that hour's (or day's) events on the Events tab.
  Every health check has a small tile underneath, worst first. **Events** has the grouped list and the full message and XML, and
  **Timeline and more** has the timeline, app crashes, graphics and crash dump panels. The HTML report follows the
  same order.
- **Health checks** alongside the events: free space per drive, disk health (Storage/SMART), pending reboot, last
  Windows update, antivirus (Defender or a third-party product via Security Center), uptime, BitLocker on the
  Windows drive, battery wear (laptops only), Windows activation, firewall (Windows Firewall per profile, or a
  third-party firewall registered with Security Center), devices with driver problems in Device Manager, and TPM and
  Secure Boot. Checks that need
  attention get a card with the fix, every check has a tile on the Overview, there's a `Health:` block in the ticket
  summary, and they're part of the overall red/amber/green.
- **One-click fixes**: problem cards have buttons that open the right Windows tool: Disk Cleanup and Storage
  settings for low space, Windows Update, Windows Security, Reliability Monitor for crashes, Device Manager for
  graphics, Disk Management, Memory Diagnostic, Startup apps for slow boots, network settings and Event Viewer.
  When Defender's real-time protection is off, **Turn protection on** switches it back on after asking (Windows
  asks for admin rights; Tamper Protection or a policy can still refuse). For a remote PC the buttons open Computer
  Management and Event Viewer pointed at that PC. Saved logs get no buttons.
- **What happened just before this?** Open a problem card that has a time (a restart, a blue screen, a crash) and
  click **What happened just before this?**, click **Before this** next to a crash or restart on the timeline, or
  **Before this** on any event: the Events tab then shows every event from the 10 minutes before it (and the minute
  after, for events logged as the PC came back up). The filter bar says so, and **Show all** clears it.

  ![The 10 minutes before an app crash](screenshots/before-this.png)
- **Hide or flag unknown errors from the app**: select an event and click **Hide as harmless** to add its source
  and event ID to the known-harmless list, or **Flag this...** to add a rule (pick the area, how serious, a short
  name and optionally what it means and what to do). EventTriage writes the entry into `rules.json` (keeping your
  comments and a `rules.json.bak` of the old file) and scans the same PC or file again so you see the change.
- **Search the web**: opens a web search for the event's source and ID, such as `"Kernel-Power" event ID 41`.
  Only those two go into the search, never the message, computer or user names.
- **Save this PC's logs**: **Save / Export > Save this PC's logs (.zip)...** saves the System, Application and
  Security logs for the scan's time window as `.evtx` files (with their message text, so they open on any PC), plus
  the HTML report and ticket summary, in one zip to keep with the ticket or send to a vendor. Security needs
  administrator rights; without them it's left out and `notes.txt` in the zip says so. Live scans of this PC only.
- **History per PC**: every live scan adds a line to `%LOCALAPPDATA%\EventTriage\history\COMPUTER.jsonl` (date,
  status colour and counts only). From the second scan on, the Overview shows a dot per scan and whether the PC is
  better, worse or about the same as the last few scans.
- **Your branding**: click the gear (Settings) and add your company name and logo (png, jpg, gif, bmp or svg up to
  1 MB). They go at the top of HTML reports and the several-PCs table, with "Prepared by ..." in the footer. From the
  command line use `--brand-name` and `--brand-logo`.
- **Ticket formats**: **Save / Export** has **Copy as plain text**, **Copy as Markdown** (headings and bullets for
  Teams, Halo, GitHub and other tools that format text) and **Copy short version** (the verdict and the problems in
  a few lines). Settings picks which one the big **Copy for ticket** button uses. The CLI has `-f md` and `-f short`.
- **Reading and accessibility**: Ctrl+Plus, Ctrl+Minus and Ctrl+0 change the text size (80% to 200%; also in
  Settings). **High contrast colours** in Settings uses strong solid colours, and EventTriage switches to them by
  itself when a Windows contrast theme is on, taking that theme's colours. Icon-only buttons, the search box and the
  activity bars have names for screen readers.

  ![Settings](screenshots/settings.png)
- **Remembers where you left off**: the window opens at the same size and place, on the same tab, with the same time
  window (unless `--window` is given on the command line).
- **Saved log files**: click **Open log file...**, drag an `.evtx` file onto the window, or open one with
  `EventTriage.exe path\to\System.evtx`, to triage logs a customer saved from Event Viewer ("Save All Events
  As..."). Every Critical/Error and rule event in the file is read, whatever its age; the window covers the oldest
  to newest event. Health checks, crash dumps and graphics checks are left out, since they'd describe your PC rather
  than theirs. Pick several files at once (System and Application) to read them together.

  ![A saved log open in EventTriage](screenshots/saved-log.png)
- **Compare two PCs**: click **Compare...**, type another computer's name (or pick a recent one, or a saved log) and
  both are lined up side by side over the same time window: status, Windows build, uptime, each problem, each
  health check and each event area, differences first. **Copy for ticket** copies the differences as text.

  ![Comparing a PC with a saved log](screenshots/compare.png)
- **Recent computers**: the arrow in the Computer box (or Alt+Down) lists the last 10 remote PCs you scanned, plus
  "This computer". They're kept in `%LOCALAPPDATA%\EventTriage\settings.json`.
- **Findings**: conclusions drawn across sources, at the top of the dashboard and ticket summary. Each unclean
  restart is paired up (Kernel-Power 41 with the EventLog 6008 from the same boot, plus any crash dump), so it reads
  "Power loss or hard reset at 18:20 (no blue screen)" or "Blue screen DPC_WATCHDOG_VIOLATION at 18:20" instead of
  two events to line up by hand. Graphics trouble in the hour before a restart turns it into "Hard reset right after
  the graphics driver hung", and a graphics driver install shortly before the problems started is called out.
  Hardware errors in the hour before a restart turn it into "Hard reset after hardware errors" with the hardware fix
  first. Restarts within 15 minutes of each other are one incident and one finding ("2 hard resets at 18:20 to
  18:21 right after the graphics driver hung"), and a GPU hang that a restart finding already explains doesn't get
  its own finding or health card. Other findings: hardware errors in the window (WHEA by component, memory test failures, disk failure
  predictions), programs that crash or hang 3+ times, repeated network drops, and slow startups with the apps,
  drivers, services and Group Policy that slowed them, and security agents (Defender for Endpoint, SentinelOne,
  Huntress, CrowdStrike...) that keep crashing, especially next to another antivirus.
- **Hardware errors**: WHEA events are split into corrected PCIe, CPU and memory errors and fatal errors, with the
  component, error type and, for PCIe, the device's vendor and ID (`Realtek device 10EC:C822`) pulled from the
  message. Also flags Windows Memory Diagnostic failures, disks predicting their own failure (disk 52), Intel RST
  controller timeouts, and the CPU being slowed by firmware (heat or a weak charger).
- **App crash detail**: Application Error, Application Hang and .NET Runtime crashes grouped by program and faulting
  module. Each module is labelled (the app itself, a Windows component, the NVIDIA/AMD/Intel graphics driver, a C++
  or .NET runtime, an overlay such as RivaTuner or Discord, a security product's hook, or a third-party DLL loaded
  into the app) and exception codes are named (`0xC0000005 (access violation)`), so the fix points the right way.
- **Network checks**: DHCP failures, IP address conflicts, broken domain trust (Netlogon 3210), unreachable domain
  controllers, Kerberos "wrong server" errors (stale DNS or duplicate SPNs), DNS registration failures, Wi-Fi drops
  (disconnects the user or sleep asked for are left out), cable link down on Intel NICs and clock jumps.
- **Slow boot and logon**: startups over 2 minutes and shutdowns over 1 minute from Windows' own Diagnostics-Performance
  measurements, split into "before the desktop" and "after the desktop", and the apps, drivers, services and Group
  Policy Windows measured as slowing them, worst first. Without a slow boot, only something that cost 10 seconds or
  more is reported. Parts of Windows (svchost, explorer) are named but not blamed, and security agents get "update
  it and ask the vendor" rather than "disable it".
- **Timeline**: one list, newest first, of boots, clean shutdowns, who asked for a restart and why, sleep and wake,
  unexpected restarts and blue screens, installed updates, driver and service installs, software changes, GPU hangs,
  app crashes, hardware errors, network drops and other serious issues. Repeats within an hour fold into one line
  ("x6 until 14:20"). Shown in the app, the last 15 entries in the ticket summary, and in full in the HTML and JSON.
- **Several PCs at once**: click **Several PCs...** (or use the CLI's `--computers`, `--computers-file` or
  `--ad-group`) to scan a list of computers or an AD group four at a time and get one red/amber/green table, worst
  first, with the headline finding for each. Double-click a computer to open its full results. A PC that can't be
  reached shows as "Failed" without stopping the rest. Save the table as HTML or CSV. Name a list of computers and
  click **Save list** to pick it again next time from **Saved lists**. Above the table, filter by name or headline,
  show only red, amber or failed PCs, and sort by worst first, name, longest uptime or most findings.
- **Graphics diagnostics**: the display adapter, driver version and date (amber if over a year old, red if Device
  Manager reports a problem such as code 43), live kernel dumps in `C:\Windows\LiveKernelReports` (GPU timeouts and
  black screens Windows recovered from without a blue screen), and a scan of AMD and NVIDIA's own log folders
  (`C:\ProgramData\AMD`, `C:\AMD`, `%LOCALAPPDATA%\AMD`, `C:\ProgramData\NVIDIA`, `C:\ProgramData\NVIDIA Corporation`,
  `%LOCALAPPDATA%\NVIDIA` and `NVIDIA Corporation`, for every user profile) for error lines and crash dumps written
  in the time window. Shader caches, NVIDIA's telemetry logs and installer logs (AMD's chipset installer under
  `C:\AMD\Chipset_Software`, copies of `setupapi.dev.log`) are skipped, and lines marked as debug, info or
  warning (`(D)`, `(W)`, `[INFO]`) don't count as errors. Vendor log formats aren't documented and change between driver
  versions, so this is a keyword scan (error, failed, timeout, TDR, hang...) with the most recent lines shown.
- **Crash insight**: reads the header of each blue-screen dump in `C:\Windows\Minidump` (and `MEMORY.DMP`) to show
  the stop code by name, what it usually means, a suggested fix and the four parameters, without needing WinDbg.
  Also shows Reliability Monitor's stability index and the software, update and driver installs in the time window,
  so "the crashes started after X was installed" is easy to spot. Microsoft Store app updates are left out of that
  list (the count is shown; the JSON export keeps them with `isStoreApp`). Reading dumps needs admin.
- **Baseline compare**: after a fix, click **Save baseline**. The next scan of that computer shows a banner with what
  happened since (events after the baseline, new kinds of issue marked **New**, issues that recurred, issues not
  seen since, and health checks that changed colour), with an "Only show events since baseline" filter. The
  ticket summary includes the comparison. Baselines are saved per computer under
  `%LOCALAPPDATA%\EventTriage\baselines\`.
- **Copy for ticket** (Ctrl+Shift+C): computer name, OS build, uptime, time window, and flagged issues with
  counts and last-seen times, as plain text.
- **Save / Export** menu: Copy for ticket, a standalone HTML report (no scripts or external files), a CSV of every
  event, and Save baseline.
- **Check for updates** (status bar) asks GitHub for the newest release and offers a Download link if there is one.
  It only runs when you click it; EventTriage never checks or connects anywhere on its own.
- **Runs without admin**. If not elevated, System/Application results are shown, a banner explains that Security
  was skipped, and **Restart as administrator** relaunches it elevated with the same settings.
- **Remote computer** (optional): query a domain machine by name using your current credentials.
- **Search** (Ctrl+F) across source, event ID, level, message and flag details; "Flagged only" toggle.
- **Dark mode**, following the Windows app theme until you choose.
- Handles missing logs, access denied, unreadable records and missing message DLLs without stopping the scan;
  each log reports its own status.

## Requirements

- Windows 10 or 11 (or Server 2016+), x64.
- To build: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and optionally Visual Studio 2022
  17.8+ with the ".NET desktop development" workload.
- To run the published single-file exe: nothing else. It is self-contained.

## Build and run

```powershell
git clone https://github.com/jamesB424/crispy-tribble.git EventTriage
cd EventTriage
dotnet build EventTriage.sln -c Release
dotnet test tests/EventTriage.Tests
dotnet run --project src/EventTriage.App
```

Or open `EventTriage.sln` in Visual Studio, set **EventTriage.App** as the startup project and press F5.

### Download a release

The repository's **Releases** page has ready-made zips: the self-contained exes (rules built in), and the small
runtime-dependent versions. To make a new release, either push a version tag
(`git tag v1.1.0 && git push origin v1.1.0`) or open **Actions > release > Run workflow** and type the version. The
workflow builds, runs the unit tests, stamps the version into the exes and publishes the release.

### Publish a single-file exe

```powershell
dotnet publish src/EventTriage.App -p:PublishProfile=win-x64-singlefile
```

Output: `src/EventTriage.App/bin/Release/publish/win-x64/`

- `EventTriage.exe` (self-contained, about 70 MB, no .NET install needed, rules built in)

Copy it to a USB stick or your RMM tool's file share. In Visual Studio, right-click the App project >
Publish > `win-x64-singlefile`. The profile lives in `src/EventTriage.App/Properties/PublishProfiles/`.

#### Smaller exe (needs .NET 8 installed)

If the PCs you support already have the .NET 8 Desktop Runtime (`winget install Microsoft.DotNet.DesktopRuntime.8`),
the `win-x64-small` profile builds a single-file exe of a few MB instead:

```powershell
dotnet publish src/EventTriage.App -p:PublishProfile=win-x64-small   # bin/Release/publish/win-x64-small/
dotnet publish src/EventTriage.Cli -p:PublishProfile=win-x64-small
```

On a PC without the runtime, Windows shows a prompt with a download link instead of starting. CI uploads both
small exes as the `EventTriage-small-win-x64` artifact, and the run summary lists the exact sizes.

### Command line

```
EventTriage.exe [--computer NAME] [--window 1h|24h|boot|7d|30d] [--no-scan] [FILE.evtx ...]
```

The app scans the local machine for the last 24 hours on startup unless `--no-scan` is given. Give one or more
`.evtx` files to open them instead (so "Open with" on a saved log works).

## Command-line mode (RMM and scripts)

`EventTriageCli.exe` is a separate console exe with the same collection, rules and exports, and no window. Use it
from an RMM script, a scheduled task, or PowerShell when you can't (or don't want to) remote in.

```
EventTriageCli.exe [-c NAME] [-w 1h|24h|boot|7d|30d] [--from DATE] [--to DATE] [-f text|md|short|json|csv|html] [-o PATH]
                   [-r rules.json] [--baseline PATH] [--save-baseline PATH] [--no-health] [--all-events] [--exit-zero] [-q]
                   [--brand-name NAME] [--brand-logo PATH]
EventTriageCli.exe --computers A,B,C | --computers-file PATH | --ad-group NAME
                   [--parallel N] [--reports-dir DIR] [-w ...] [-f text|json|csv|html] [-o PATH]
EventTriageCli.exe --file System.evtx [--file Application.evtx] [-f ...] [-o PATH]
```

- Default output is the same plain-text ticket summary as "Copy summary for ticket", on standard output.
  `-f md` gives the Markdown version and `-f short` a few lines.
- `--brand-name "Contoso IT" --brand-logo logo.png` puts your name and logo on HTML reports and the HTML table.
- `-f json` gives machine-readable results (`overall`, `categories` with issues and counts, `logs`, flagged
  `events`; `--all-events` includes every event). `schemaVersion` is bumped only on breaking changes.
- Progress and warnings go to standard error, so standard output stays clean. `-q` silences them.
- `-w boot` scans since the PC last started. `--from 2026-11-28 --to 2026-11-30` scans whole days (`--to` defaults
  to today). `--file PATH` reads a saved `.evtx` file instead of a live PC (repeat it for more files).
- **Exit codes:** `0` green, `1` amber, `2` red, `3` scan failed (e.g. remote unreachable), `4` bad arguments.
  An RMM monitor can alert on exit code 2. Use `--exit-zero` if your tool treats any non-zero exit as a failure.
- Run elevated (RMM agents usually run as SYSTEM) to include the Security log.
- `--save-baseline PATH` saves this scan as a baseline; `--baseline PATH` adds a "Since baseline" section to the text
  and JSON output (new kinds of issue, recurring issues, issues not seen since, health changes). Both can be used
  in the same run to compare with the last scan and then roll the baseline forward.
- **Several computers**: `--computers PC01,PC02`, `--computers-file pcs.txt` (one per line, `#` comments) and
  `--ad-group "Workstations"` (nested groups included, needs a domain-joined PC) can be combined. They're scanned
  `--parallel N` at a time (default 4) and printed as one table, worst first, in the chosen `-f` format.
  `--reports-dir DIR` also saves each PC's full HTML report, linked from the HTML table. The exit code is the worst
  status; a PC that couldn't be scanned counts as amber, and `3` means none could be scanned.

```powershell
# RMM script: attach the summary to the ticket and alert on red
.\EventTriageCli.exe -q > summary.txt; if ($LASTEXITCODE -eq 2) { exit 1001 }
# Did the fix hold? Save a baseline now, compare next week
.\EventTriageCli.exe -q --save-baseline C:\Temp\pc01-base.json
.\EventTriageCli.exe -q --baseline C:\Temp\pc01-base.json
# What happened since the last reboot?
.\EventTriageCli.exe -w boot
# A log file a customer sent
.\EventTriageCli.exe --file C:\Temp\System.evtx --file C:\Temp\Application.evtx -f html -o C:\Temp\theirs.html
# JSON for a dashboard
.\EventTriageCli.exe -f json -w 7d -o C:\Temp\triage.json
# Every workstation in an AD group, one HTML table with a full report per PC
.\EventTriageCli.exe --ad-group "Workstations" -w 7d -f html -o C:\Temp\fleet.html --reports-dir C:\Temp\pcs
```

Publish it with `dotnet publish src/EventTriage.Cli -p:PublishProfile=win-x64-singlefile`
(about 35 MB self-contained, rules built in). CI uploads it as the `EventTriageCli-win-x64` artifact.

## Signing the exes yourself

The release exes aren't signed, so Windows shows "Unknown publisher" and SmartScreen may ask you to confirm. On your
own PCs you can sign them with a self-signed certificate. It only helps on PCs where you've installed your
certificate; everywhere else they still look unsigned. The scripts are in `scripts/signing/` (get them with
**Code > Download ZIP** on GitHub) and run in PowerShell on Windows. If PowerShell refuses to run them, first run
`Set-ExecutionPolicy -Scope Process Bypass` in that window.

**1. Make a certificate (once).** On your main PC:

```powershell
cd scripts\signing
.\New-SigningCert.ps1
```

Choose a password when asked. This creates `%USERPROFILE%\EventTriage-signing\` with:

- `EventTriage-signing.cer`: the public certificate. Copy this to your other PCs.
- `EventTriage-signing.pfx`: the private key. Keep it (and your password) safe, and never put it in git or on a
  shared drive. If it leaks, anyone can sign software your PCs will trust: delete it, untrust the old `.cer` with
  `Trust-SigningCert.ps1 -Remove`, and make a new one.

**2. Trust it on each PC (once per PC).** In an administrator PowerShell window, with the `.cer` copied over:

```powershell
.\Trust-SigningCert.ps1 -CerPath C:\path\to\EventTriage-signing.cer
```

This adds it to that PC's Trusted Root and Trusted Publishers stores. `-Remove` undoes it.

**3. Sign the exes (after each download).**

```powershell
.\Sign-EventTriage.ps1 -Path C:\Tools\EventTriage
```

It signs every `EventTriage*.exe` in the folder, with a timestamp so the signature stays valid after the
certificate expires. Check it with right-click > Properties > Digital Signatures, or
`Get-AuthenticodeSignature C:\Tools\EventTriage\EventTriage.exe` (Status should be `Valid` on a PC that trusts
your certificate).

**Optional: let the release workflow sign for you.** In the repository on GitHub, go to Settings > Secrets and
variables > Actions and add two secrets:

- `SIGNING_PFX_BASE64`: the contents of `EventTriage-signing.pfx.base64.txt` (made in step 1).
- `SIGNING_PFX_PASSWORD`: the password.

Releases are then signed automatically and include `EventTriage-signing.cer`. Without the secrets, releases stay
unsigned as before. Delete the `.base64.txt` file once the secret is saved.

## Health check thresholds

| Check | Amber | Red | Source |
|---|---|---|---|
| Free space (each fixed drive) | under 15% or 15 GB | under 5% or 5 GB | `Win32_LogicalDisk` |
| Disk health | a disk reports Warning | Unhealthy, or SMART predicts failure | `MSFT_PhysicalDisk`, `MSStorageDriver_FailurePredictStatus` (admin) |
| Pending reboot | Windows servicing, Windows Update or computer rename pending | | registry (pending file renames alone are shown but stay green) |
| Last Windows update | over 35 days | over 60 days | `Win32_QuickFixEngineering` |
| Antivirus | signatures over 3 days old | over 7 days, or no active antivirus | `MSFT_MpComputerStatus`, `SecurityCenter2` |
| Uptime | over 30 days | over 90 days | |
| BitLocker | Windows drive not encrypted, or protection suspended | | `Win32_EncryptableVolume` (admin) |
| Battery health (laptops) | under 80% of design capacity | under 60% | `BatteryStaticData`, `BatteryFullChargedCapacity` |
| Windows activation | grace period | not activated | `SoftwareLicensingProduct` |
| Firewall | off for some profiles | off for all profiles (and no other firewall) | `MSFT_NetFirewallProfile`, `SecurityCenter2` |
| Device drivers | any device with a Device Manager problem code (disabled devices left out) | | `Win32_PnPEntity` |
| TPM / Secure Boot | no TPM, TPM not ready, or Secure Boot off | | `Win32_Tpm` (admin), registry |

| Blue screens | | any crash dump in the time window | `C:\Windows\Minidump\*.dmp`, `MEMORY.DMP` (admin; `\\NAME\ADMIN$` for remote) |
| Stability index | under 6 | under 3 | `Win32_ReliabilityStabilityMetrics` (Reliability Monitor) |

The crash dump check reads only the dump header (stop code, parameters, time), so it's quick even for a large
`MEMORY.DMP`. Naming the exact faulting driver needs symbols and a stack walk; for that, open the dump in WinDbg and
run `!analyze -v`. The software changes list comes from `Win32_ReliabilityRecords` (MSI installs and removals,
Windows Update installs and failures, driver installs).

A check that can't run (access denied, class missing on that Windows edition, Remote Registry off for a remote
scan) shows as grey "Unknown" with the reason and never changes the overall colour. `EventTriageCli --no-health`
skips them.

## Permissions

| What | Standard user | Administrator |
|---|---|---|
| System log | Yes | Yes |
| Application log | Yes | Yes |
| Security log (4625, 4740) | Skipped, with banner | Yes |

The app is marked `asInvoker`; it never forces elevation. Use **Restart as administrator** in the banner when you
need failed logons and lockouts.

### Remote computers

Type a computer name in the **Computer** box (blank means this PC) and press Scan or Enter. Requirements:

- Your account is a local administrator on the target (or in its *Event Log Readers* group; Security also needs
  admin or the "Manage auditing and security log" right).
- The target's firewall allows the **Remote Event Log Management** inbound rules (RPC).
- OS name/build come from the remote registry, which needs the *Remote Registry* service; if it is off, OS shows as
  Unknown. Uptime comes from the latest Kernel-General 12 (OS started) event.

If the machine can't be reached or refuses access, a red banner explains what to check.

## Adding and editing rules

The rules are built into the exe (`src/EventTriage.Core/Rules/default-rules.json`), so nothing else needs to sit next
to it. Your own rules go in `rules.json` next to `EventTriage.exe`: **Edit rules** in the status bar creates it the
first time, as a short file with `"addToBuiltIn": true` and empty `rules` and `ignore` lists. Entries you add there
come before the built-in ones, so they win. Hide as harmless and Flag this write to the same file. Edit it in any
text editor, then click **Reload rules** (or restart). If it has a mistake, the app shows a banner with the line
number and falls back to the built-in rules so a typo never breaks a triage.

A `rules.json` without `"addToBuiltIn": true` (like the full copy shipped before 1.7.1) replaces the built-in rules
completely. Use that only if you want full control; an old unedited copy is best deleted so you get new rules.
The CLI reads the same file next to `EventTriageCli.exe`, or the one you pass with `--rules`.

Comments (`//`) and trailing commas are allowed.

```jsonc
{
  "categoryOrder": [ "Disk / storage", "BSOD / unexpected shutdown" ],
  "rules": [
    {
      "source": "Microsoft-Windows-Security-Auditing",
      "eventIds": [4625],
      "log": "Security",
      "category": "Failed logons / lockouts",
      "severity": "Medium",
      "title": "Failed logon",
      "explanation": "Someone failed to log on. A few are typos; many can mean brute forcing or a stale saved password.",
      "details": "Account {TargetDomainName}\\{TargetUserName}, logon type {LogonType|logonType}, source IP {IpAddress}",
      "escalateAtCount": 10
    }
  ]
}
```

| Field | Required | Meaning |
|---|---|---|
| `source` / `sources` | Yes (one of them) | Event provider/source name, or a list of names that share the rule. |
| `eventIds` | Yes | One or more event IDs. |
| `log` | No | `System`, `Application`, `Security`, or any other log name such as `Microsoft-Windows-WLAN-AutoConfig/Operational`. Leave out to match any log. Rules with `"log": "Security"` decide which Security event IDs are collected, and naming another log makes EventTriage read that log for the rule's IDs. |
| `category` | Yes | Dashboard category. New category names get their own tile automatically. |
| `severity` | No (default `Medium`) | `Low`, `Medium`, `High` or `Critical`. Low/Medium make the tile amber; High/Critical make it red. |
| `title` | No | Short label for the badge and summary (defaults to the category). |
| `explanation` | Recommended | Plain-English meaning and next steps, shown in the detail pane, report and tooltip. |
| `details` | No | Template filled from the event's data (see below). |
| `fix` | Recommended | Suggested fix or next step. Shown in the detail pane, under each issue in the ticket summary (`Fix: ...`), and in the HTML/CSV/JSON exports. |
| `messageContains` | No | Only match events whose message or data contains one of these strings (case-insensitive). |
| `levels` | No | Only match these levels: `Critical`, `Error`, `Warning`, `Information`, `AuditFailure`, `AuditSuccess`. Useful when a provider logs good news under the same ID (Ntfs 98 at Information means "volume is healthy", so the built-in rule only flags Critical/Error/Warning). |
| `escalateAtCount` | No | When this many matching events are found, the issue counts as Critical (red), e.g. 10 failed logons. |
| `data` | No | Only match when every listed event data item matches its regular expression (case-insensitive), e.g. `{ "BugcheckCode": "^0$" }`. Use `#0`, `#1`... for unnamed items. |
| `notData` | No | Don't match when any listed data item matches, e.g. `{ "updateTitle": "^[0-9A-Z]{12}-" }` to skip Store apps. |
| `anyEventId` | No | `true` matches every event ID from the source(s) instead of `eventIds`, e.g. all errors from `amdkmdag`. |

**Source names are forgiving.** Matching ignores case, spaces, hyphens and a leading `Microsoft-Windows-`, and it
checks both the provider name and the legacy `EventSourceName`. So `Kernel-Power`, `kernel power` and
`Microsoft-Windows-Kernel-Power` are the same, `DNS Client` matches `Microsoft-Windows-DNS-Client`, and `BugCheck`
matches the WER provider that logs blue screens. To find a name, open the event in EventTriage (or Event Viewer >
Details > XML) and copy `Provider Name`.

**Detail templates**

- `{FieldName}` inserts a named `<Data Name="FieldName">` value from the event XML (case-insensitive).
- `{#0}`, `{#1}`... insert data items by position, for classic events without names (e.g. Application Error 1000).
- `{LogonType|logonType}` turns `3` into `3 (Network)`; `{param2|win32}` turns a Service Control Manager code
  like `%%1053` (or an HRESULT like `%%2147943515`) into `error 1053: The service did not respond...`;
  `{BugcheckCode|bugcheck}` shows `0 (no blue screen: ...)` or a hex stop code; `{#5|livekernel}` turns a
  LiveKernelEvent code like `141` into `141 (VIDEO_ENGINE_TIMEOUT_DETECTED)`; `{BootTime|ms}` turns `183400` into
  `183 s`; `{msg:Primary Device Name|pcidevice}` turns `PCI\VEN_10EC&DEV_C822...` into `Realtek device 10EC:C822`;
  `|upper` and `|lower` also exist.
- `{msg:Label}` takes the value after `Label:` in the event's message, for providers that put their details in the
  text (WHEA's `Component:` and `Error Type:`). A label matches the end of the line's label, so `{msg:Component}` also
  finds `Reported by component: Processor Core`.
- A named field that isn't in the event data falls back to the message line with the same words, so
  `{FriendlyName}` also finds `Friendly Name : Dropbox`.
- Missing values show as `-`. If none of the fields exist on an event, no details line is shown.

If two rules match the same event, the first one in the file wins.

**Adding the Security log's "audit log cleared" event, for example:**

```json
{ "source": "Microsoft-Windows-Eventlog", "eventIds": [1102], "log": "Security",
  "category": "Security changes", "severity": "High", "title": "Security log cleared",
  "explanation": "Someone cleared the Security log. Check who, and whether it was expected.",
  "details": "Cleared by {SubjectDomainName}\\{SubjectUserName}" }
```

### Known-harmless events (noise control)

The `ignore` list in `rules.json` hides events that show up as Errors on healthy machines, such as DCOM 10016.
They are left out of the dashboard, the grouped list and the "other events" count, and the ticket summary gets one
line like `Known-harmless events hidden: 23 (DCOM 10016 x20, ESENT 455 x3)`. Tick **Show harmless** above the list to
see them (greyed, with a "Harmless" badge and the reason); the CSV export always includes them.

```json
"ignore": [
  { "source": "DistributedCOM", "eventIds": [10016], "log": "System",
    "reason": "DCOM permission noise from built-in Windows components." }
]
```

Ignore entries use the same `source`/`sources`, `eventIds`, `log`, `levels`, `messageContains`, `data` and `notData`
fields as rules, plus a `reason`. A known-culprit rule always wins, so an event can never be both flagged and hidden
(give the rule a `notData` filter to hand specific events over to the ignore list).
Built-in entries: Microsoft Store app update failures (WindowsUpdateClient 20 for `9WZ...`-style app IDs), services
stopped by shutdown (7023 with error 1115), Downloaded Maps Manager 7023, DCOM 10005, 10010 and 10016, ESENT 455/490,
Security-SPP 16385, WMI 10, Perflib 1008/1023, Schannel 36887/36874, normal-length startups and shutdowns
(Diagnostics-Performance 100/200), smart card probes with no user (4625 with `0xC000038x` and user `-`), Kerberos 11
smart card name mapping on non-domain PCs, HAL 20/21 (ACPI Time and Alarm Device), Kernel-Boot 29 (fast startup
skipped) and .NET Runtime 1022 (profiler couldn't attach).

The ticket summary's last line lists the most common events no rule matched
(`Other Critical/Error events not matching a known rule: 15 (SideBySide 33 x5, ...)`) so you can decide what deserves
a rule or an ignore entry.

`messageContains` (on rules or ignore entries) narrows a match to events whose message or data contains any of the
given strings, case-insensitive, for example `["OUTLOOK.EXE", "WINWORD.EXE"]`.

### Built-in rules

| Category | Source and event IDs |
|---|---|
| Disk / storage | disk 7, 11, 51, 52 (predicted failure), 153; storahci / stornvme 129; Intel RST (iaStor*) 9, 129; Ntfs 55, 98 (Warning or worse); volmgr 161 |
| BSOD / unexpected shutdown | Kernel-Power 41 (split into "no blue screen" for bugcheck 0 and "after blue screen"); BugCheck 1001; EventLog 6008; volmgr 46 (crash dumps not set up) |
| Hardware errors | WHEA-Logger 17 (PCIe), 19 (CPU), 47 (memory), 18 (fatal), any other WHEA error; MemoryDiagnostics-Results 1102, 1202; Kernel-Processor-Power 37 (CPU slowed by firmware); ACPI 13 (embedded controller timeout) |
| Failed logons / lockouts | Security 4625 (smart card and Windows Hello failures separately, as Low), 4740 |
| Service failures | Service Control Manager 7000, 7001, 7023, 7031, 7034 |
| App crashes / hangs | Application Error 1000, Application Hang 1002, .NET Runtime 1026 |
| Network / DNS | DNS Client 1014, 8015/8018/8019/8020 (registration); Dhcp-Client 1001, 1002, 1003; Tcpip 4199 (IP conflict); NETLOGON 3210 (trust broken), 5719; Security-Kerberos 4; WLAN-AutoConfig 8002, 8003; Intel NIC 27 (link down) |
| Group Policy | GroupPolicy 1129, 1085 |
| Windows Update | WindowsUpdateClient 20 (install failed; Store app failures go to the harmless list) |
| Display / drivers | Display 4101 (driver reset); nvlddmkm 153 (GPU reset), 13/14 (graphics exception), any other nvlddmkm error; any error from AMD's amdkmdag/amdkmdap/amdwddmg/atikmdag/amdfendr/amdlog; WER 1001 "LiveKernelEvent" with the code decoded |
| Certificates / TLS | CertificateServicesClient-AutoEnrollment 6, 13; Schannel 36870 |
| Time sync | Time-Service 36 (not synced for a day), 50 (clock off by 5+ seconds), 129, 134 (time source unreachable) |
| Slow boot / logon | Diagnostics-Performance 100 (startup over 2 minutes), 101-110 (what slowed it), 200 (shutdown over 1 minute), 201-203 |

Office and Teams crashes and hangs (Application Error 1000 / Application Hang 1002 for OUTLOOK.EXE, WINWORD.EXE,
EXCEL.EXE and friends) get their own "Office app crash/hang" issue with Office-specific fixes.

## Project structure

```
EventTriage.sln
├─ src/
│  ├─ EventTriage.Core/         net8.0, no Windows APIs: models, rules.json loader, rule engine,
│  │                            grouping/dashboard analysis, XPath query builder, ticket/CSV/HTML exporters
│  ├─ EventTriage.Collection/   net8.0-windows: EventLogReader collector, elevation check/restart, machine info
│  ├─ EventTriage.Cli/          console exe (EventTriageCli.exe) for scripts and RMM tools
│  └─ EventTriage.App/          WPF app (MVVM): views, view models, themes, publish profile
└─ tests/
   ├─ EventTriage.Tests/        xUnit tests for rule matching, parsing, grouping, queries and exports (any OS)
   └─ EventTriage.SmokeTests/   Windows-only: real event log reads and the real window (opt-in, see below)
```

## Tests

```powershell
dotnet test tests/EventTriage.Tests
```

The unit tests cover every built-in rule, source-name normalisation, log restrictions, 4625/4740/1000 detail
extraction, malformed XML, rule-file validation and fallback, query building, grouping, red/amber/green and
escalation logic, and the ticket/CSV/HTML output.

The smoke tests write two test events to the Application log and attempt one bad network logon, so they are skipped
unless you opt in:

```powershell
$env:EVENTTRIAGE_SMOKE = "1"; dotnet test tests/EventTriage.SmokeTests
```

They read the real logs, open the real main window, run a scan, search, filter, export, switch to dark mode, fail
on any WPF binding error, and save screenshots plus a sample ticket summary and reports to `smoke-artifacts/`.
CI (`.github/workflows/build.yml`) runs both suites on `windows-latest` and uploads the published exe.

## Troubleshooting

- **"Security events skipped"**: run as administrator (button in the banner).
- **A message says "The description for event ID ... could not be found"**: the provider's message DLL isn't on
  this PC (common for remote scans or uninstalled software). The raw event data is shown underneath and the XML is
  always available.
- **"stopped at 20,000 events"**: a very noisy log; the newest 20,000 per log are kept. Use a shorter window.
- **rules.json banner**: the message includes the line number of the problem.
