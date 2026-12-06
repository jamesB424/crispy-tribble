# EventTriage

**What's wrong with this PC?** EventTriage reads a Windows PC's event logs, picks out the problems that matter
(failing disks, blue screens, power loss, crashing apps, network drops, slow startups...) and tells you in plain
English what's wrong and what to do about it.

Built for MSP technicians: one exe, no install, and a summary you can paste straight into a ticket.

![EventTriage after a scan](docs/screenshots/main-light.png)

## Download

Get the latest version from the **[Releases page](https://github.com/jamesB424/crispy-tribble/releases/latest)**.

| File | What it is |
|---|---|
| `EventTriage.exe` | Just the app. Download and run it. Nothing to install. |
| `EventTriage-<version>-win-x64.zip` | The app and the command-line tool (`EventTriageCli.exe`). |
| `EventTriage-<version>-win-x64-small.zip` | The same, a few MB each, for PCs that already have the .NET 8 Desktop Runtime. |

The rules are built into the exe, so it runs on its own. To add your own, click **Edit rules** (or Hide as harmless /
Flag this): that creates a small `rules.json` next to the exe with just your additions. If you kept a full `rules.json`
from a version before 1.7.1, delete it unless you edited it, because it replaces the newer built-in rules.

Windows may say "Unknown publisher" because the exes aren't signed. To sign them for your own PCs, see
[signing the exes yourself](docs/guide.md#signing-the-exes-yourself).

## How to use it

1. Run `EventTriage.exe` on the PC (right-click > **Run as administrator** to include failed logons).
   It scans the last 24 hours straight away.
2. Read the Overview: a big green, amber or red status, a card for each problem, and a strip showing when things
   happened. Click a card for the full fix, or one of its buttons to open the right Windows tool.
3. Click **Copy for ticket**, or **Save / Export** for an HTML report you can send.

To check another PC, type its name in the **Computer** box (the arrow lists recent ones). To check lots of PCs at
once, click **Several PCs...**. To see what's different between two PCs, click **Compare...**. Got a saved `.evtx`
from a customer? Drag it onto the window or click **Open log file...**.

Pick **Since last boot** or **Custom range...** in the time box to look at exactly the period you care about.
Click a bar in the activity strip, or **What happened just before this?** on a crash, to see just those events.
Select an event to **Search the web** for it, **Hide as harmless** or **Flag this...**. The gear button adds your
company name and logo to reports and changes the text size (Ctrl+Plus / Ctrl+Minus).

## What it checks

- **Crashes and restarts**: blue screens (with the stop code explained), power loss, hard resets.
- **Hardware**: failing disks, memory errors, PCIe and CPU errors, overheating.
- **Apps**: programs that keep crashing or hanging, and which DLL or driver is to blame.
- **Graphics**: driver resets, GPU hangs, and AMD/NVIDIA log errors.
- **Network**: Wi-Fi drops, DHCP and DNS problems, broken domain trust.
- **Security**: failed logons, lockouts, and security agents that keep crashing.
- **Slow startups**: which app, driver or service is slowing the boot.
- **Health**: low disk space, disk health, pending reboot, Windows updates, antivirus, uptime, BitLocker, battery
  wear, Windows activation, firewall, devices with driver problems, TPM and Secure Boot.

Known-harmless noise (like DCOM 10016) is hidden automatically.

## From a script or RMM tool

```powershell
# Plain-text summary; exit code 0 = green, 1 = amber, 2 = red
.\EventTriageCli.exe -q > summary.txt

# HTML report for the last 7 days
.\EventTriageCli.exe -w 7d -f html -o C:\Temp\report.html

# Since the last reboot, or a log file someone sent you
.\EventTriageCli.exe -w boot
.\EventTriageCli.exe --file C:\Temp\System.evtx

# A whole AD group in one table
.\EventTriageCli.exe --ad-group "Workstations" -f html -o C:\Temp\fleet.html
```

## More detail

The **[full guide](docs/guide.md)** covers everything else:
[all features](docs/guide.md#features),
[command-line options](docs/guide.md#command-line-mode-rmm-and-scripts),
[health check thresholds](docs/guide.md#health-check-thresholds),
[permissions and remote PCs](docs/guide.md#permissions),
[editing rules](docs/guide.md#adding-and-editing-rules),
[building from source](docs/guide.md#build-and-run) and
[troubleshooting](docs/guide.md#troubleshooting).

## License

[MIT](LICENSE)
