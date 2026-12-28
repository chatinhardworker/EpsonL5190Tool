# Epson L5190 Wi-Fi Maintenance Tool

Windows x64 WinForms utility, retaining the original Epson-CTRL/SNMP maintenance functions and bundling the upstream EWR 1.6.2 engine for its EEPROM waste-pad workflow.

## Included functions
- UDP broadcast discovery and local subnet scan
- Printer status, serial number, maintenance-box state and ink levels
- Waste and borderless counter read
- Normal head cleaning and Power Clean
- Printer restart
- Epson/Printer MIB OID walk and TCP port probe
- WIC Reset Utility launcher
- Experimental temporary `rw` reset path
- **EWR 1.6.2 integration:** read-only status and interactive waste-pad reset using the upstream engine, its model database, pre-write backup and post-write read-back verification

## EWR integration
The Windows build embeds the official [RxNaison/Epson-Waste-Reset v1.6.2](https://github.com/RxNaison/Epson-Waste-Reset/tree/v1.6.2) release (`ewr.exe`, `database.json`, and its Apache-2.0 license) inside the main EXE. On first use, these components are extracted to `%LOCALAPPDATA%\EpsonL5190Tool\EWR-1.6.2`; no sidecar files are required beside the EXE.

Use **EWR Durum (Salt Okunur)** first. The **EWR Atık Sıfırla** button starts the upstream interactive reset flow for L5190 and the entered printer IP. EWR itself asks for its final confirmation; the application does not pass `--yes` and does not silently authorize writes.

The upstream L5190/L5196/L5198 profile reports read key 1943 (hex `0x0797`), write-key fields, and separate main/platen counter groups. This is upstream database data, not independent hardware validation of every L5190 firmware revision. EWR may refuse network writes when firmware locks the maintenance channel; use USB if EWR explicitly requires it. Never bypass a refusal by forcing writes.

## v0.5.0 safety
- The original L5190 EEPROM write/reset path remains blocked; reset is delegated to the upstream EWR engine.
- The old experimental `rw` path remains separate and is not treated as a successful reset based on an `NA` response.
- Reset only after the physical waste-ink pads have been cleaned/replaced. Counter reset does not service the pads.
- EWR status mode is read-only. Reset mode is interactive and requires EWR's own confirmation.

## Build
GitHub Actions publishes one self-contained Windows x64 EXE. The embedded EWR engine and model database are extracted automatically when an EWR action is first used.
