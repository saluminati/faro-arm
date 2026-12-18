# FaroArm / Gage Reader

Desktop DRO for a **FARO Gage** (or other USB FaroArm) using the installed **FaroArm USB driver + FaroArm Manager**. It is intentionally *not* CAM2: no Sentinel license, no CAD compare, no inspection programs.

Built against the driver assemblies under `C:\Program Files\Common Files\FARO Shared\`, with the live pose path confirmed via REA on `FaroArm.Interfaces.dll` / `FaroArm.Net.dll` and FARO’s public USB / Manager docs.

## How data flows

```
FARO Gage (USB)
   → FaroUsb / FaroArmUsb5 (kernel + native)
   → FaroArm Manager (must be running and connected)
   → FaroArm.Net / FaroArm.Interfaces  (IFaroArmManager → IFaroArm → FaroArmUpdate)
   → this app (ArmSession + WPF DRO)
```

| Data | Driver source |
|------|----------------|
| Tip X/Y/Z (mm), A/B/C (°) | `FaroArmUpdate` event |
| Joint encoder angles 1–N | `FaroArmUpdate.Angle1…Angle7` |
| Probe buttons | `FaroArmUpdate.Buttons` |
| Steady / encoders referenced | `ArmAtRest`, `EncodersReferenced` |
| Model / S/N / firmware / probe Ø | `IFaroArm.ArmModel`, `SerialNumber`, `FirmwareVersion`, `GetProbe()` |

`FaroArmModel` on this driver install includes `Gage`, `FaroGage`, and `GageMax` (among Quantum / Edge / etc.). Connection type for the Gage is normally `FaroUsb`.

## Run

1. Install USB driver **6.12.153** (or the version FARO lists for your Gage):  
   [USB Driver for FaroArm, ScanArm, and Gage](https://knowledge.faro.com/Hardware/FaroArm_and_ScanArm/FaroArm_and_ScanArm/Driver_for_the_USB_FaroArm-ScanArm-Gage)
2. Power the Gage, plug USB, open **FaroArm Manager** and connect:  
   `C:\Program Files\Common Files\FARO Shared\FaroArm.Manager.exe`  
   ([Manager intro](https://knowledge.faro.com/Hardware/FaroArm_and_ScanArm/FaroArm_and_ScanArm/FaroArm_Manager_Introduction_and_General_Instructions))
3. In Manager diagnostics, confirm live position updates.
4. Build and run:

```powershell
cd C:\Users\ipe99\Documents\FaroArmReader
dotnet run -c Debug
```

Green handle button, **Capture**, or **Space** stores a point. **Zero here** measures from the tip instead of the arm base. Export writes CSV.

### Alignment and features

- **XYZ datums:** collect ≥3 points per plane → **Create XYZ datums** (DRO/table in part frame). **Save align** / **Load align** stores those plane hits as JSON.
- **Distance** (2 pts) / **Angle** (3 pts, vertex in the middle).
- **Hole ID** / **Circle OD** / **Sphere** / **Cylinder** → collect points → **Fit selected**. Tip Ø compensation adds for ID, subtracts for OD/sphere.

## What this is / isn’t

**Is:** a CAM2-style *readout* of pose, joints, buttons, and captured points for your own workflows.

**Isn’t:** CAM2 itself (GD&T, CAD overlay, feature trees, licensed plugins). Official custom apps that need the full FaroArm SDK docs go through [FARO Support / NDA SDK](https://knowledge.faro.com/Hardware/FaroArm_and_ScanArm/FaroArm_and_ScanArm/Software_Developers_Kit_(SDK)_for_the_FaroArm). Legacy Gage models may be limited; Gage Max is what FARO documents for current SDK support.

## Related

[cktlco/faro-arm-visualizer](https://github.com/cktlco/faro-arm-visualizer) uses the same Manager + DLL connection and republishes JSON over ZeroMQ.
