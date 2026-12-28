# Epson L5190 Wi-Fi Maintenance Tool

Windows x64 WinForms utility based on the supplied Epson-CTRL/SNMP source.

## Included functions
- UDP broadcast discovery and local subnet scan
- Printer status, serial number, maintenance-box state and ink levels
- Waste and borderless counter read/reset
- Normal head cleaning and Power Clean
- Printer restart
- Epson/Printer MIB OID walk and TCP port probe
- WIC Reset Utility launcher
- Experimental temporary `rw` reset path

## v0.4.0 safety changes
- Displays the detected L5190 read key as `0x0797`.
- Does not expose the unverified `Maribaya` candidate as a confirmed write key.
- Blocks L5190 EEPROM counter reset/write until the exact firmware write key is independently verified. Read-only counter inspection remains available.

## Safety
Waste-counter reset does **not** clean or replace physical waste-ink pads. Inspect/service the pads first; resetting a counter with saturated pads can cause ink overflow and printer damage.

The L5190 EEPROM profile in the supplied source is inferred from related models (L4160/L3150), not independently confirmed for every L5190 firmware. EEPROM write/reset must be treated as unverified until validated on the exact printer and firmware. Do not run destructive operations merely to test connectivity.

Power Clean consumes substantially more ink than normal cleaning. The temporary `rw` operation is experimental and must not be assumed to work on locked firmware.

## Build
GitHub Actions publishes a self-contained Windows x64 single-file executable on each push to `main` and on manual workflow dispatch.
