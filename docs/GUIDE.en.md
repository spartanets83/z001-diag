# Z001 Diag · Working with a vehicle

## 1. Installation

Extract the portable ZIP for your processor into a separate writable folder. Run App/Z001Diag.App.exe and read the warning. There is no demo mode: the program works with a vehicle only. App/portable.flag enables portable mode. Back up App/sessions before replacing the folder.

The release is unsigned. Compare Get-FileHash .\z001-diag-win-x64.zip -Algorithm SHA256 with SHA256SUMS from a trusted source. Substitute the ARM64 filename if appropriate. Stop if they differ. If SmartScreen warns about an unknown publisher, check the source and hash. Use More info to proceed only if you trust the build and local policy allows it. Keep protection enabled.

## 2. Cable and Ethernet

Buy a passive BMW ISTA/E-Sys ENET OBD-II to RJ45 cable and a gigabit USB 3.0 Ethernet adapter if needed. Compare the plug with the manufacturer’s diagram. With the cable disconnected, inspect Ethernet contacts 3, 11, 12 and 13. Ask the supplier about the factory activation resistor on pin 8. Its use depends on the vehicle. Never bridge pins. An ELM327 cannot carry DoIP.

Park and connect ENET. In Windows 11 open Settings → Network & internet → Ethernet. Wait for 169.254.x.x on the wired adapter. If needed, record your existing settings, choose manual IP assignment and set an unused address such as 169.254.10.10 with mask 255.255.0.0 (/16). Leave gateway and DNS empty. Restore your previous settings afterwards.

Select that adapter and connect. After two seconds of UDP silence the program tries direct TCP. The profile includes 169.254.19.1 and 169.254.1.1. Compare the VIN with the vehicle documents. Stop and check the adapter and profile if it differs.

## 3. Safety and full check

Work while parked. Reading places load on modules and can wake the car. Monitor the 12 V supply and stop long operations on a low voltage warning. Only permitted readings remain available in motion. Never operate the laptop while driving. Stop polling and record the time of any unusual warning.

Start a full check in Overview. Wait for identification, faults and the battery snapshot to finish. No reply means a module did not respond in time. It may be asleep. NRC means a negative response. Unsupported (group probe) is inferred from a group response. Raw view shows the request and reply. Compare the sources of a mileage warning. A fault snapshot may be older than the current reading.

In Faults select a code, read its status and request details while parked. Save the snapshot before service. A code alone cannot identify a failed part. Only available read-only SRS information is shown. It cannot establish crash history. The application does not repair the vehicle.

**Clearing faults.** Run a full check first: it saves the snapshots of all codes in the session. The car is in P, switched on and not charging. In Faults choose “Clear faults…”, select the modules, tick the confirmation and choose “Clear”. Modules with active codes are not selected by default: an active code returns at once until its cause is removed. The application sends one request to each module, reads all modules again and shows the result. The earlier check with its snapshots stays in Sessions & reports. Then switch the car off, lock it for 5–10 minutes, drive a few kilometres and repeat the full check. Save a report before a service visit: snapshots cannot be restored in the modules after clearing.

## 4. Battery and charging

SOC is the current state of charge. Capacity-based SOH compares usable capacity with rated capacity. Check the source, conditions and interval. Experimental interpretations need confirmation. A missing result indicates insufficient usable data. Compare cell spreads at similar current, temperature and SOC. Colour indicates a threshold and cannot establish a diagnosis.

In Charging & 12 V enter the rated Ah from the label and start recording. Aim for at least a 30 percentage point rise in BMS SOC at 10–40 °C. Stop recording after charging. A pause over two minutes can invalidate the result. The estimate uses integrated charge and the SOC change. With a kWh rating, uncertain group voltage widens the interval. Treat an estimated rating as preliminary. Enter label data if the rating conflicts with the measurement.

**Battery self-checks.** The battery module itself checks insulation, the HVIL loop, contactors, precharge, balancing, overheating, the fuse and the sensors. After a full check, Battery health shows the result of each group. “No faults” means the module stored no code of that group. “Not finished yet” means a check has not completed since the memory was cleared; it is not a fault. The application starts nothing and does not measure insulation resistance. Only a workshop qualified for high voltage may use a megohmmeter. With an active insulation fault do not drive or charge the car; contact a workshop.

**Comparing states** (Zeekr 001 2024). In Battery health press the parked button, then switch the car to READY and press READY, and press the charging button while charging. The car stands still. Each reading takes 20–40 seconds. The application shows which identifiers differ and saves a CSV table. Their meaning is not known yet.

**Acceleration.** In Parameters choose the Acceleration preset and start recording while standing still, then drive off. A passenger operates the laptop while driving. Stop the recording after the car has stopped.

## 5. Optional checks

Only after normal checks, while parked, select the battery module (BECM 0x1635 on 2021–2023, BMU 0x1695 on 2024 — the Battery buttons) and cautious research for previously unread ranges. Do not explore SRS or bypass a block after refusal. An extended session requires separate consent. Save raw bytes, time, conditions and profile version.

Install Android SDK Platform-Tools separately and set the path to adb.exe. On supported versions, tapping the orange button near the top of the display about ten times opens the engineering menu. Select ADB Peripheral, connect the DHU with a USB data cable and authorise only your own computer. Read DHU and vehicle information, then disable debugging. Display SOC may differ from BMS SOC because of buffers. Compare units and sources.

"Download full backup" copies APKs, system folders, settings and logs and, with the checkbox, the internal storage files. If the DHU already has root, the program adds app data and partition images by itself; if a root manager asks for permission on the DHU screen, allow it within 30 seconds. Without root these parts are skipped. Keep 50 GB of disk space free, or 150 GB with root. Leave the cable and the car on until it ends. The backup folder has a README.txt; do not give the folder to anyone.

## 6. Sessions, reports and privacy

In Sessions & reports select a VIN and date. Compare two checks of the same car. Choose a language, HTML or PDF and a privacy level. Full retains identifiers. Masked retains the first 11 VIN characters and technical bytes for analysis while hiding known serials. Unknown payloads may still be sensitive. Anonymous removes more detail. Review files, photos and multimedia logs before sharing.

Use ZIP to transfer a session. Import creates a separate marked copy. Use CSV for spreadsheets, JSON for software and JSONL or pcapng for frames. An offline bug bundle includes OS and adapter information without MAC addresses. Keep the original session directory private.

On Overview, Pre-purchase check runs a full check and saves a short report for seller or buyer: conclusion, VIN and odometer across modules, battery state, faults in plain words, airbags. Overview also lists changes since the previous check of the vehicle. In Battery health, Measure capacity estimates the BMS capacity in 10–20 minutes. Charging & 12 V shows a charging summary and the 12 V battery state.

## 7. Troubleshooting

Windows may classify a 169.254 network as unidentified and public. You can decline inbound firewall access. Wait for direct TCP since SEA gateways often stay silent on UDP. The app and installer leave firewall rules unchanged. If TCP fails, check link lights, adapter selection, IP address, cable and other connected testers.

If ADB cannot see the DHU, check Peripheral mode, cable, driver and authorisation prompt. Truncated output is incomplete. After an interruption open the session in the library and check the last saved points before starting another poll.

## 8. Vehicle check · E.2

1. Check parking, 12 V supply, ENET and the 169.254.x.x address. Connect a charger if possible.
2. Photograph the car display showing SOC, mileage and range. Note the time.
3. Connect, verify VIN and note elapsed seconds.
4. Run a full check. Record module count, faults and the battery snapshot. Save the session and report.
5. Repeat after 10 minutes. Compare codes and note any new faults.
6. Record the Battery preset for five minutes while parked. Mark climate control on and off.
7. If possible record the Charging preset during 30–60 minutes of AC charging.
8. On a 2024 Zeekr 001 the battery answers as BMU 0x1695. In Research press Battery: known DIDs, then Check DIDs (about a minute). If time allows, press Battery: DID search and Check DIDs (25–30 minutes in careful mode; if the search stops, press Continue rather than the Battery button again). Photograph the on-screen SOC before and after. Optionally read DHU data over USB.
9. Send the acceptance reviewer session ZIPs at the agreed privacy level or the App\sessions folder, the App\logs folder, a bug bundle, screen photos and a description of unusual behaviour. Include times of warnings, failures and delays.
