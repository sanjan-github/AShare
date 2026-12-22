---
status: resolved
trigger: "Seamless Control Phone mouse struggles on laptop-to-phone edge switch, stutters/lags on phone screen, and sometimes exits before reaching the left edge"
created: 2026-12-22T09:26:15+05:30
updated: 2026-12-22T09:45:00+05:30
---

## Symptoms
- **Expected:** Moving the mouse past the laptop edge onto the phone moves smoothly onto the phone screen at matching pace, glides smoothly without stutter/lag across the full phone screen (all the way to the left/right edges), and cleanly returns to Windows only when crossing back over the phone's inner edge.
- **Actual:**
  1. When switching from laptop screen to phone screen, the mouse struggles to move forward.
  2. While on the phone screen, the mouse stutters and lags heavily.
  3. Sometimes the mouse does not even reach the left edge before returning or stalling.
- **User advice to evaluate:** Reducing phone screen DPI (`wm density`) or adjusting scaling so cursor movement keeps pace without struggling.

## Evidence & Eliminated Hypotheses
- Live device (`SM_M346B`, Android 17 / SDK 37): `wm size` = `1080x2340` (`ROT_270` landscape reports `2340x1080` in `dumpsys input`), `Physical density: 450`, `Override density: 389`, `Pointer Speed: 0`, `Use mouse acceleration: true`, `DisplayTopologyGraph`: `FloatRect(0, 0, 962.47, 444.22)`.
- Windows host: `SPI_GETMOUSE = [6, 10, 1]` (Enhance Pointer Precision ON), `VirtualScreen = 0,0,3840,1080` (`DISPLAY1` 125% + `DISPLAY6` 100% under `PerMonitorV2`).
- **Why reducing `wm density` does NOT fix the issue:** `wm density` leaves Windows `Enhance Pointer Precision`, `awaitingAnchorLock` 80 ms drops, WPF UI thread stalls, and non-linear Android `CursorInputMapper` acceleration intact, while shrinking all UI elements globally.

## Root Causes (Verified)
1. **Entry stall (`awaitingAnchorLock` 80 ms drop + homing burst):** `SeamlessPhoneControlBridge.cs` dropped all forward `WM_MOUSEMOVE` events for up to 80 ms while waiting for `SetCursorPos(anchorX, anchorY)` within `<= 3 px`, while synchronously calling `SetWindowPos` and `BeginInvoke` on the WPF UI thread and writing a `~100`-packet homing burst.
2. **Stutter & lag (`WH_MOUSE_LL` on WPF UI thread + Windows ballistics + unpaced ADB coalescing):** `WH_MOUSE_LL` delivered Windows' post-acceleration (`[6, 10, 1]`), slow-quantized pixel delta on the WPF UI thread instead of unaccelerated `WM_INPUT` (Raw Input) on a dedicated native Win32 thread, and unpaced `Channel` coalescing sent irregular `dx` bursts over ADB TCP that destabilized Android's `dx / dt` velocity estimator.
3. **Failure to reach left edge (open-loop `virtualPhoneX` vs Android acceleration + stale portrait `wm size`):** Android's `CursorInputMapper` accelerates fast right sweeps and attenuates slow left sweeps, so linear `1:1` `virtualPhoneX` returned to Windows (`< -10 px`) while Android's cursor was still short of `x = 0` (compounded when rotated to `2340x1080` landscape).

## Resolution Plan
Tracked in Phase `8.1` (`.planning/phases/08.1-.../`):
1. Move hooks + `WM_INPUT` Raw Input onto a dedicated high-priority native Win32 message-pump thread (zero WPF UI contention).
2. Capture raw `RAWMOUSE` (`lLastX, lLastY`) deltas directly via `WM_INPUT` (`RIDEV_INPUTSINK`) with `WH_MOUSE_LL` used only to trigger edge cross and suppress Windows clicks/cursor moves via `ClipCursor` + `SetCursorPos` on the primary monitor (NOT on the DPI seam!) — eliminating `awaitingAnchorLock` and Windows Enhance Pointer Precision completely.
3. Pace UHID mouse reports at a steady `8 ms` (`125 Hz`) cadence with zero-alloc `5-byte` standard `scrcpy` HID mouse format (`buttons, dx(i8), dy(i8), vWheel(i8), hWheel(i8)`) and immediate flush on clicks/wheel/keys.
4. Track live phone display rotation/size (`dumpsys display` / `wm size`), calibrate smooth entry homing, add a `~80 px` return-edge push margin (so Android's cursor always finishes reaching the inner edge before returning to Windows), and expose a **Mouse speed** preset (`0.75x / 1.0x / 1.5x / 2.0x`) in Control Phone UI.
