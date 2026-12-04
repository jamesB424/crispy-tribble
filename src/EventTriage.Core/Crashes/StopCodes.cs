namespace EventTriage.Core.Crashes;

/// <summary>A bug check (blue screen stop code) in plain English.</summary>
public sealed record StopCode(uint Code, string Name, string Meaning, string Fix);

public static class StopCodes
{
    private const string Analyze =
        "For the exact driver, open the dump in WinDbg (Microsoft Store) and run !analyze -v.";

    private static readonly Dictionary<uint, StopCode> Table = new StopCode[]
    {
        new(0x0A, "IRQL_NOT_LESS_OR_EQUAL", "A driver touched memory it shouldn't at a raised IRQL. Almost always a faulty driver, occasionally bad RAM.",
            "Update or roll back recently changed drivers (network, storage, antivirus filter drivers first). If it persists, run Windows Memory Diagnostic."),
        new(0x1A, "MEMORY_MANAGEMENT", "Memory manager found corrupted structures. Often bad RAM or unstable overclock (XMP/EXPO), sometimes a driver.",
            "Run Windows Memory Diagnostic or MemTest86, disable XMP/EXPO to test, update the BIOS and chipset drivers."),
        new(0x1E, "KMODE_EXCEPTION_NOT_HANDLED", "A kernel-mode driver raised an exception nothing handled.",
            "Update or remove recently installed drivers and security software. " + Analyze),
        new(0x24, "NTFS_FILE_SYSTEM", "The NTFS driver hit a problem, usually disk corruption or a failing disk.",
            "Run chkdsk /scan, check disk health (SMART), update storage drivers and firmware."),
        new(0x3B, "SYSTEM_SERVICE_EXCEPTION", "An exception happened while running a system call, usually in a driver (graphics drivers are common).",
            "Update the graphics driver (clean install with DDU if needed) and recently changed drivers. " + Analyze),
        new(0x50, "PAGE_FAULT_IN_NONPAGED_AREA", "Invalid memory was referenced: faulty driver, antivirus filter driver, or bad RAM.",
            "Update or roll back recent drivers and security software, then test RAM."),
        new(0x7A, "KERNEL_DATA_INPAGE_ERROR", "Windows couldn't read kernel data back from the page file: disk, cable or controller trouble.",
            "Check disk health (SMART), reseat or replace SATA cables, update storage firmware and drivers, run chkdsk."),
        new(0x7B, "INACCESSIBLE_BOOT_DEVICE", "Windows lost access to the boot drive during startup: storage driver, BIOS SATA/RAID/VMD mode change, or disk failure.",
            "Undo recent BIOS storage mode changes (AHCI/RAID/VMD), check the disk, repair with Startup Repair."),
        new(0x7E, "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "A system thread raised an exception nothing handled, usually in a driver.",
            "Update or roll back recently changed drivers. " + Analyze),
        new(0x7F, "UNEXPECTED_KERNEL_MODE_TRAP", "A CPU trap the kernel didn't expect: hardware fault, overheating, overclock, or a driver stack overflow.",
            "Remove overclocks, check temperatures and RAM, update the BIOS."),
        new(0x9F, "DRIVER_POWER_STATE_FAILURE", "A driver didn't finish a sleep/wake or power transition in time. Common with network, USB and graphics drivers.",
            "Update chipset, network, USB and graphics drivers. Try disabling Fast Startup and USB selective suspend."),
        new(0xA0, "INTERNAL_POWER_ERROR", "Power policy manager hit a fatal error, often during hibernate.",
            "Update chipset and storage drivers and the BIOS; try powercfg /h off then on to rebuild the hibernation file."),
        new(0xBE, "ATTEMPTED_WRITE_TO_READONLY_MEMORY", "A driver tried to write to read-only memory.",
            "Update or remove recently changed drivers. " + Analyze),
        new(0xC2, "BAD_POOL_CALLER", "A driver made a bad memory pool request.",
            "Update or remove recently changed drivers and security software."),
        new(0xC4, "DRIVER_VERIFIER_DETECTED_VIOLATION", "Driver Verifier caught a driver breaking the rules.",
            "If Driver Verifier was turned on deliberately, the named driver is the culprit; turn it off with verifier /reset."),
        new(0xC5, "DRIVER_CORRUPTED_EXPOOL", "A driver corrupted the memory pool.",
            "Update or remove recently changed drivers. " + Analyze),
        new(0xD1, "DRIVER_IRQL_NOT_LESS_OR_EQUAL", "A driver accessed pageable or invalid memory at a raised IRQL. Network and Wi-Fi drivers are frequent culprits.",
            "Update or roll back network, Wi-Fi, VPN and antivirus drivers. " + Analyze),
        new(0xEF, "CRITICAL_PROCESS_DIED", "A critical Windows process (csrss, wininit, smss...) exited. Often disk or system file corruption.",
            "Run sfc /scannow and DISM /Online /Cleanup-Image /RestoreHealth, check disk health."),
        new(0xF4, "CRITICAL_OBJECT_TERMINATION", "A critical process or thread ended unexpectedly, often from storage I/O failures.",
            "Check disk health and cables, update storage drivers and firmware."),
        new(0xFC, "ATTEMPTED_EXECUTE_OF_NOEXECUTE_MEMORY", "Code tried to run from non-executable memory: driver bug or memory corruption.",
            "Update or remove recently changed drivers, test RAM."),
        new(0x101, "CLOCK_WATCHDOG_TIMEOUT", "A CPU core stopped responding. Usually CPU, overclock, BIOS or power delivery.",
            "Remove overclocks/undervolts, update the BIOS, check CPU temperatures and the power supply."),
        new(0x116, "VIDEO_TDR_FAILURE", "The graphics driver stopped responding and couldn't be reset.",
            "Clean-install the graphics driver (DDU), check GPU temperatures and power, remove GPU overclocks."),
        new(0x117, "VIDEO_TDR_TIMEOUT_DETECTED", "The graphics driver timed out (Windows recovered, live dump).",
            "Update the graphics driver, check GPU temperatures and power."),
        new(0x119, "VIDEO_SCHEDULER_INTERNAL_ERROR", "The graphics scheduler found a fatal problem, almost always the GPU driver.",
            "Clean-install the GPU driver, remove GPU tuning/overclocks, check GPU temperatures and power."),
        new(0x141, "VIDEO_ENGINE_TIMEOUT_DETECTED", "A graphics engine stopped responding and Windows reset it (live dump, no blue screen).",
            "Update or clean-install the GPU driver, remove GPU tuning/overclocks, check GPU temperatures and power cables."),
        new(0x144, "BUGCODE_USB3_DRIVER", "The USB 3 driver stack hit a problem (often a live dump, no blue screen).",
            "Update chipset and USB controller drivers and the BIOS; try another port or unplug hubs and docks."),
        new(0x193, "VIDEO_DXGKRNL_LIVEDUMP", "The DirectX graphics kernel captured a live dump of a graphics problem.",
            "Update or clean-install the GPU driver."),
        new(0x142, "VIDEO_TDR_APPLICATION_BLOCKED", "An application was blocked from using the GPU after causing repeated graphics timeouts (live dump).",
            "Update the application and the GPU driver; remove GPU tuning/overclocks."),
        new(0x187, "VIDEO_DWMINIT_TIMEOUT_FALLBACK_BDD", "The display driver failed to start in time at boot, so Windows fell back to the basic display driver (live dump).",
            "Clean-install the GPU driver (DDU or AMD Cleanup Utility first)."),
        new(0x1A8, "VIDEO_DXGKRNL_BLACK_SCREEN_LIVEDUMP", "Windows detected a black screen from the graphics stack and captured a live dump.",
            "Update or clean-install the GPU driver, check the display cable and monitor, and try another port."),
        new(0x1B0, "VIDEO_MINIPORT_FAILED_LIVEDUMP", "The graphics driver reported a failure and Windows captured a live dump.",
            "Update or clean-install the GPU driver; remove GPU tuning/overclocks."),
        new(0x1B8, "VIDEO_MINIPORT_BLACK_SCREEN_LIVEDUMP", "The graphics driver reported a black screen and Windows captured a live dump.",
            "Update or clean-install the GPU driver, check the display cable and monitor, and try another port."),
        new(0x15E, "BUGCODE_NDIS_DRIVER_LIVE_DUMP", "A network driver hit a problem Windows recovered from (live dump).",
            "Update the network or Wi-Fi driver."),
        new(0x1A6, "BLUETOOTH_ERROR_RECOVERY_LIVEDUMP", "The Bluetooth stack recovered from an error (live dump).",
            "Update the Bluetooth/Wi-Fi combo driver and chipset drivers."),
        new(0x1F5, "APPLICATION_HANG_KERNEL_LIVEDUMP", "An application hung and Windows captured a kernel live dump.",
            "Check Application Hang events for the program, then update it."),
        new(0x161, "LIVE_SYSTEM_DUMP", "A live dump was taken on request (diagnostic tools), not a failure.",
            "No fix needed unless other errors point somewhere."),
        new(0x124, "WHEA_UNCORRECTABLE_ERROR", "The hardware reported a fatal error (CPU, RAM, PCIe or bus).",
            "Check the WHEA-Logger events, remove overclocks/XMP, update the BIOS, test RAM, check temperatures and the PSU."),
        new(0x133, "DPC_WATCHDOG_VIOLATION", "A driver spent too long at DPC level. Often storage (SSD firmware, iaStor/storahci) or network drivers.",
            "Update SSD firmware, storage controller and network drivers."),
        new(0x139, "KERNEL_SECURITY_CHECK_FAILURE", "The kernel detected corruption of a critical data structure, usually a driver bug.",
            "Update or remove recently changed drivers, run sfc /scannow. " + Analyze),
        new(0x13A, "KERNEL_MODE_HEAP_CORRUPTION", "A driver corrupted the kernel heap.",
            "Update or remove recently changed drivers, especially graphics and security software."),
        new(0x154, "UNEXPECTED_STORE_EXCEPTION", "The memory store component hit an exception, usually a storage or disk problem.",
            "Check disk health and SSD firmware, update storage drivers, run chkdsk."),
        new(0x18B, "SECURE_KERNEL_ERROR", "The secure kernel (VBS/Memory integrity) hit an error.",
            "Update the BIOS and drivers; check for incompatible drivers under Core isolation."),
        new(0xE2, "MANUALLY_INITIATED_CRASH", "Someone forced a crash deliberately (keyboard CrashOnCtrlScroll or NotMyFault).",
            "No fix needed if it was intentional."),
        new(0x1C8, "MANUALLY_INITIATED_POWER_BUTTON_HOLD", "The power button was held to force a crash dump while the PC was hung.",
            "Look for the reason it hung: storage, graphics and power events before this time."),
    }.ToDictionary(s => s.Code);

    /// <summary>Graphics stack codes (TDRs, engine timeouts, black screens), blue screen or live dump.</summary>
    private static readonly HashSet<uint> Graphics = [0x116, 0x117, 0x119, 0x141, 0x142, 0x187, 0x193, 0x1A8, 0x1B0, 0x1B8];

    public static bool IsGraphics(uint code) => Graphics.Contains(code & 0x0FFFFFFF);

    public static StopCode Lookup(uint code) =>
        Table.TryGetValue(code, out var s) ? s
        : Table.TryGetValue(code & 0x0FFFFFFF, out s) ? s with { Code = code } // 0x1000007E-style variants
        : new StopCode(code, "UNKNOWN_STOP_CODE", "Look up this stop code in Microsoft's bug check reference.",
            "Search \"bug check 0x" + code.ToString("X") + "\" on learn.microsoft.com. " + Analyze);
}
