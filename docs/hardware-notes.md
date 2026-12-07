# Hardware notes

Live facts from the test PC, gathered with `tools/Gust.Probe` (Task 4, spec §9 step 1a) on 2026-12-04.
Unelevated shell; Thermaltake software (`TTRGBPlus`, `TTRGBPLUSGUI_V3`, `Thermaltake Tool`) not running
before any write. Bytes are hex, byte 0 = report id `00`. The probe prints a report up to its last
non-zero byte; the rest of the report (65-byte input reports, 193- or 65-byte output reports) is zero.

Device instance ids on this page are made up; each PC has its own.

## Controllers (`list`)

```
0x2137 RiingTrio tested out=65 in=65 key=HID\VID_264A&PID_2137\7&AAAAAAAA&0&0000
0x2260 RiingQuad tested out=193 in=65 key=HID\VID_264A&PID_2260\8&BBBBBBBB&0&0000
0x2261 RiingQuad tested out=193 in=65 key=HID\VID_264A&PID_2261\8&CCCCCCCC&0&0000
```

Opening each device for read/write worked without admin rights.

## Read fan (`33 51 <port>`)

Round trips 0–9 ms. Before any write, every port read 100%:

- 0x2260: `00 33 51 01 FF 64 A6 06`, `00 33 51 02 FF 64 84 06`, `00 33 51 03 FF 64 6F 06`, `00 33 51 04 FF 64 24 06`, `00 33 51 05 FF 64 57 06` (1702, 1668, 1647, 1572, 1623 rpm)
- 0x2261: `00 33 51 01 FF 64 AB 06`, `00 33 51 02 FF 64 8F 06`, `00 33 51 03 FF 64 79 06`, `00 33 51 04 FF 64 F2 05`, `00 33 51 05 FF 64 AC 06` (1707, 1679, 1657, 1522, 1708 rpm)
- 0x2137: `00 33 51 0n FF 64 00 00` for n = 1–5 (100%, 0 rpm on every port)

## Init (`FE 33`)

Init is acknowledged, and it does not change any speed.

- 0x2260 `init`: sent `00 FE 33`, reply `00 FE 33 FC FF 64 57 06` (+1 ms). Read before: all five ports 100%; read after: all five 100% (1697, 1689, 1652, 1561, 1611 rpm).
- 0x2137 `init`: sent `00 FE 33`, reply `00 FE 33 FC` (rest zero). Read before and after: all five ports 100%, 0 rpm.

Gust sends Init with no reply expected; the ack stays in the input buffer and the next request's flush drops it.

Bytes 4–7 of the 0x2260 Init ack (`FF 64 57 06`) repeat the previous fan reply (port 5: 100%, 0x0657 rpm). The controller seems to reuse its reply buffer: bytes after the `FC` are leftovers, not data.

## Set fan speed (`32 51 <port> 01 <percent>`)

The ack is `00 32 51 FC`, as `TtProtocol.IsAck` expects, so there was no code change. As with Init, bytes 4–7 are leftovers from the previous reply.

0x2260 `set 2260 1 60`:

```
-> 00 32 51 01 01 3C
<- +0 ms 00 32 51 FC FF 64 4B 06
read-back +507 ms   00 33 51 01 FF 3C A1 06   60% 1697 rpm
read-back +1023 ms  00 33 51 01 FF 3C 5F 06   60% 1631 rpm
read-back +1539 ms  00 33 51 01 FF 3C 95 05   60% 1429 rpm
read-back +2054 ms  00 33 51 01 FF 3C 13 05   60% 1299 rpm
read-back +2570 ms  00 33 51 01 FF 3C EF 04   60% 1263 rpm
read-back +3082 ms  00 33 51 01 FF 3C C8 04   60% 1224 rpm
```

The speed byte shows the new value at once, and RPM falls over the following seconds.

**66 s with no traffic** (last read 08:30:09, next 08:31:15):

```
<- 00 33 51 01 FF 3C 72 04   port 1: 60% 1138 rpm   (ports 2-5 still 100%)
```

The speed holds: it neither reverts nor drops when the controller hears nothing.

`set 2260 1 100`:

```
-> 00 32 51 01 01 64
<- +0 ms 00 32 51 FC FF 64 4A 06
read-back +515 ms   00 33 51 01 FF 64 78 04   100% 1144 rpm
...
read-back +3083 ms  00 33 51 01 FF 64 5B 06   100% 1627 rpm
```

A full read afterwards showed all five ports at 100% (1647, 1694, 1651, 1572, 1614 rpm).

## Lighting (one solid red frame to port 1, direct mode `24`)

Each frame was acknowledged within 1 ms. Colour not confirmed by eye: Quad and Trio fall back to their own effect about 3 s after the last frame. Fan reads worked normally afterwards.

- 0x2260 (Quad): sent `00 32 52 01 24` + 54 × `00 FF 00` (G R B), reply `00 32 52 FC 01 64 4E 06`.
- 0x2137 (Trio), three chunks `00 32 52 01 24 03 <1,2,3> 00` + up to 19 × `00 FF 00`. Replies:
  - `00 32 52 FC 01 24 03 01`
  - `00 32 52 FC 01 24 03 02`
  - `00 32 52 FC 01 24 03 03`

  After the `FC`, the Trio's ack echoes the request bytes from position 3 on (port, mode, `03`, chunk).

Gust never waits for a lighting reply (Task 3). The acks land in the input buffer and the next request's flush drops them.

## Save (2026-12-05, through the installer)

- 0x2137 (Trio): saved. `SaveAllAt100Async` returned true; `install-state.json` marks it `saved100`.
- 0x2260 and 0x2261 (Quads): **the save freezes them.** Two tries: first with the 250 ms reply budget, then
  with 5 s plus 2 s quiet. Neither acked `32 53`. Afterwards every HID write to the Quad failed (the probe printed
  `WRITE FAILED`) on fresh handles too, until `pnputil /restart-device` on its USB parent
  (`USB\VID_264A&PID_2260&11111111&0&1`, `USB\VID_264A&PID_2261&22222222&0&1`). Fans held their last speed
  (100%) the whole time. OpenRGB's Riing Quad code (read for facts only) sends no save at all.
- Since then Gust never sends the save to a Riing Quad (`TtFamilies.SupportsSave`), and the service restarts a
  controller's USB device when a reopen takes no write (`UsbDeviceRestarter`).

## Boot speed

Not measured (spec §9 step 1b dropped by the owner). Before any Gust write on 2026-12-05 the Quads read 60% on every
port (the Trio too): the speed they boot at, most likely saved earlier by Thermaltake's app. The Quads keep
booting at that speed until the service's first write (about 2 s after the service starts).

## End state

Every fan was left at 100% on 0x2260, 0x2261 and 0x2137. This was confirmed with `read` on each at the end of Task 4 (see the task report).

## Live verification (Tasks 10-14, 2026-12-05, elevated)

- **PawnIO (Task 10):** winget installed 2.2.0; driver service `PawnIO` running. `temps` in 2.0 s:
  CPU 77 C, GPU 49.7 C, `pawnIoMissing: false`. Board fans found: CPU Fan 0 rpm, Pump Fan 1807 rpm,
  System Fan #1-#6 0 rpm (read only; Gust never writes them).
- **Console run (Task 11):** data folder ACL as specified; 3 controllers, 15 of 15 writes at 100%; Auto drove
  85-100% (CPU 71-80 C); Manual 60 reported 60 on every port; console stop: final fail-safe 15 of 15, every
  port then read 100%.
- **Install (Task 12):** `sc qc` AUTO_START, LocalSystem, Program Files path; three 2000 ms restarts; failure
  flag TRUE; Thermaltake task Disabled; service RUNNING; logs inherit the folder ACL (Users RX only).
- **Kill test (Task 14.1):** at Manual 60, `Stop-Process -Force` on the service: back 2.4 s later, every port
  100% at the first state, then 60% about 3 s later once temperatures were fresh.
- **Sleep test (14.2), Thermaltake test (14.3):** not run; they need the owner (Ready-to-test list).
- **Resources (14.4):** 5 min, Rainbow, window closed: CPU 0.076% of the machine. Working set: service
  103 MB, tray 67 MB, 170 MB together. **Over the 100 MB target.**
- **CPU load (14.5):** Auto, 32 busy jobs. CPU 70 C, 92 C 10 s later, 99 C within about 70 s, with every
  case fan at 100%; the load was stopped early (98 C or more for 20 s). Judge: `PASS`, largest lag 1.0 s
  (`docs/load-test.csv`). **The cooler/pump is the limit**, not the case fans.
- **Uninstall and reinstall (14.6):** uninstall exit 0; service gone; Thermaltake task back to Ready;
  `C:\Program Files\Gust` gone; every port of all three controllers read 100%. Reinstall exit 0; the Trio was
  not saved again, the Quads were skipped; service RUNNING; final state every port 100%.

## v2 piece 2: motherboard and graphics card facts (2026-12-06, elevated, `Gust.Probe board` / `boardseq`)

LibreHardwareMonitorLib 0.9.6. Thermaltake's apps were not running. The service was running (it reads the board, never wrote it).

**What is offered**

- **Board:** "MSI PRO Z690-A DDR4 (MS-7D25)", fan chip **Nuvoton NCT6687D**, `/lpc/nct6687d/0`.
  - 8 headers: CPU Fan, Pump Fan, System Fan #1 to #6.
  - Each has a fan sensor `/lpc/nct6687d/0/fan/<i>` and a **control** `/lpc/nct6687d/0/control/<i>` with range 0-100. The same index pairs a fan with its control.
  - Only Pump Fan spins (about 1800 rpm). The others read 0 rpm.
  - At boot, the controls read CPU 99-100, Pump 100, System 60 (mode `Undefined`, which means the BIOS has it).
- **Graphics card:** "NVIDIA GeForce RTX 5080", `/gpu-nvidia/0`.
  - Fans `/gpu-nvidia/0/fan/1` and `/fan/2`; controls `/gpu-nvidia/0/control/1` and `/control/2` with range **30-100**.
  - Both fans idle at 30-31%, about 1100 rpm.

**Writes (never below 70%)**

- **Pump header** (`SetSoftware`): 100, then 70, then 100. The control read back each value (mode `Software`). The pump stayed at 1785-1818 rpm the whole time, so this pump does not follow the header's PWM.
- **Pump header, handed back** (`SetDefault`): the control went to **40%** and stayed there, not the 100% it had at boot. The pump rpm did not change.
  - The BIOS's own pump setting is lower than what it showed at boot. **Handing the pump back can lower it.**
  - Restored with `boardhold /lpc/nct6687d/0/control/1 100`, which exits without closing the library. It then read 100.
- **Empty header System Fan #1:**
  - 100, then **close** the library: on reopening, the control read **40**, not its BIOS 60. Closing the library writes its own value; it is not a hand-back.
  - 100, then `SetDefault`: the control ramped 98, 94, 91, 85, 82 and settled at 60 (its BIOS curve). `SetDefault` is the real hand-back.
- **Graphics card fan 1:**
  - 100, then 70: the rpm rose 1192 to about 2450; the control read back each value.
  - `SetDefault`: the control went to 31% and the rpm fell. That is the card's own curve.
  - 100, then **close**: on reopening, the control still read **100** and the rpm kept rising (2779). **Closing does not hand the card back.**
  - Restored with `boarddefault /gpu-nvidia/0/control/1`, which brought it to 30%.

**End state:** pump header 100, System Fan #1 60, CPU Fan 100 (BIOS curve), graphics card fans 30% on the card's own control.

**What this decides (spec §6, §15)**

- Control is offered on this PC for every board header and both graphics card fans, so piece 2 ships with full control for the board. The graphics card source is piece 3.
- **On exit or a fail-safe, Gust must not close the board part of the library after writing 100%.** Closing writes the library's own value (seen as 40%), which can be lower. Leave the controls at 100% and let the process end. The board takes back its own control at power-up.
- **Closing the graphics card part does not hand back**, so on exit the card's fans stay at 100% (piece 3).
- **Hand-back is `SetDefault`, and only on the user's switch.** For the pump it lowered the header to 40%. A hand-back must never be a safety action, and the window warns that the board's own pump setting may be lower.
- The live write test cannot show a pump slowing down, because this pump ignores the header. Floors are proven by read-back percent and unit tests.
- Gust never closes the LHM Computer after a board write; hand-back after a service restart restores the state at that process's first write.

## v2 piece 3: graphics card fans (2026-12-06)

- Uses the facts from the piece 2 section: `/gpu-nvidia/0`, fans 1 and 2 paired with controls 1 and 2, range 30-100. `SetDefault` hands a fan back to the card's own curve (about 30% at idle). Closing the library does not hand back.
- Graphics card calls hold their own lock (`GpuGate`), never the motherboard's, so a stalled card driver cannot hold back a board fan. The GPU part's temperature update takes the same lock.
- A card chip looks its hardware up by identifier on every call, because the library's 30 s GPU re-enable replaces its GPU objects.
- After any write, board or card, Gust never closes the library. On exit, card fans Gust controls stay at 100% until the PC restarts or the user gives them back.
- Same known limit as the board: after Gust restarts without a PC restart, a give-back restores what the old Gust process last set, not the card's curve. Restart the PC to get the curve back.
- Live check: `tools\live-gpu.ps1`, elevated, run by the owner.
