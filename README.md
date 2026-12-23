# ME7 Workshop

Tuning tools for the Bosch ME7.1 in one place (formerly "Kennfeld"; settings and projects carry over).

A Windows tuner for any car running the Bosch ME7.1 **8D0907551M** (the 2.7T twin-turbo ECU, manual-gearbox
software). Nothing in it assumes a particular car's hardware: turbos, injectors, MAF housing, MAP sensor and the
rest are entered by you in the Car setup panel and tool dialogs. It puts the core tuning maps first (and every
other map in your XDF after them), checks edits against safety limits, and refuses to
save a file unless its checksums have been corrected and verified. Reading and writing the ECU stays in the
free [NefMoto flasher](https://github.com/NefMoto/NefMotoOpenSource).

> **Use at your own risk.** A bad file or a bad write can leave the ECU unable to start the car, and
> aggressive boost, timing or fuel changes can destroy the engine or turbos. Always keep a full read of your
> ECU, have a boot-mode recovery setup ready before the first flash, and confirm every change with logs.

## What it does

1. **Open** any 1 MB ME7.1 file (a stock read, your own base file, or a previously tuned file) and the matching
   TunerPro `.xdf` definition. Only a wrong file size is refused. A file with no ECU ID, another part number,
   a software version that doesn't match the definition's title, or maps whose axes don't look right with this
   definition opens with a warning you can accept.
2. **Checks the base file's checksums** with ME7Sum. If they don't pass you're asked whether to open it anyway;
   saving from the app always corrects the checksums and checks them again.
3. **Edit** only the essential maps, grouped as load and boost request, boost control, fueling, timing,
   limiters and sensor scaling. Changed cells are highlighted; hover a cell to see its stock value.
4. **Safety checks** run after every edit. Warnings (more timing than stock, load past 191%, boost past what
   the stock MAP sensor can read, leaner than stock, raised rev limit, KRKTE changed without TVUB) must be
   acknowledged. Errors (a decreasing MAF curve, NMAXF less than 300 rpm above NMAX, bytes changed outside the
   essential maps) block saving.
5. **Save** a new file. The app corrects checksums with ME7Sum into a temporary copy, checks that copy again,
   and only then writes it to the name you chose. The stock file is never overwritten.
6. **Tools** (they do the maths you ask for; they never pick tuning values):
   - *Linked maps*: editing KFMIRL rebuilds KFMIOP as its inverse (and the other way round), the same for
     KFMSNWDK and KFWDKMSN, and NMAXF is kept 300 rpm above NMAX. Optionally, edits to KFZW / KFZWOP are
     mirrored to KFZW2 / KFZWOP2. Each can be switched off in the toolbar.
   - *Throttle body resize*: enter stock and new bore; KFMSNWDK is scaled by the bore-area ratio, KFWDKMSN is
     rebuilt as its inverse, and WDKUGDN moves to the angle that passes the same flow as stock did.
   - *Injector calculator*: enter flow, rated pressure, fuel pressure and an optional multiplier; it writes
     KRKTE with S4wiki's formula for the 2.7T (32.9 / flow at your pressure), with an E85 tick box and an ethanol
     content (%) box: the blend's stoich is worked out from the content (ethanol 9.0, gasoline 14.7, mixed by mass;
     E85 ≈ 9.8) and KRKTE is multiplied by 14.7 ÷ that.
   - *Profiles*: save edits as named profiles (for example 91 and E85), load one onto the stock file, or compare.
   - *2-step / no-lift shift*: installs setzi62's launch control and no-lift-shift code for the M-box from the
     [S4wiki guide](https://files.s4wiki.com/docs/ME7.x_LC_NLS_rev003.pdf), only on a file whose ignition routine
     matches the guide byte for byte, then unlocks its settings. The guide says it needs the later-style coil
     driver. It has not been tested on a running car by this project; have boot-mode recovery ready.
   - *MAP sensor* dropdown (stock 2.5 bar, 3 bar, 4 bar): 3 and 4 bar add the "5120" patch from the S4wiki
     definition (9 code constants, plus every pressure value it lists halved or doubled so it keeps its real
     value), and also rescales 10 pressure limits that list misses, such as the hot-engine boost limit LDPBN and the
     believable ambient pressure range PUSMIN/PUSMAX. Files patched without those (builds up to 45) get a warning
     when opened. Entries no pressure check uses are left alone and listed.
     DSLGRAD/DSLOFS are filled in (3 bar 658.82 / -63.53, 4 bar 875 / 62.5, supplied by the owner; overwrite them
     if your sensor differs). Those values are for Bosch 0 281 002 401 (3 bar) and 0 281 006 059 (4 bar). Safety
     checks use the sensor's range (3000 / 4000 hPa) as the boost ceiling, and check that the boost sensor fault
     voltages (UADPLMN/UADPLMX) still cover the whole range with the new slope and offset. Picking stock again takes
     the patch out and puts the file's values back.
   - *Load axis* dropdown: "16-bit" adds the definition's 16-bit KFZW/KFZW2/KFZWMS load axis patch so ignition maps can
     go above 191% load. The new axis starts as a copy of stock and shows up as "KFZW load axis" under Timing.
   - Both patches are only installed when the code bytes match stock 0002 exactly, are saved in profiles, and
     haven't been tested on a running car by this project.
7. **Logs and suggestions**: start ME7Logger (free, by setzi62; you download it) from the app, or load its CSV
   logs. "Prepare logger config" turns on the variables the analysis needs in the template ME7Info makes for
   your file. The analysis reports knock retard, boost vs request, load vs request, injector duty and intake
   temps, and works out cell-by-cell suggestions from what was logged: timing pulled from KFZW/KFZW2 cells
   where knock retard showed up (by the amount the ECU already pulled), and MLHFM scaled by part-throttle fuel
   trims or, if you pick a wideband column, by wideband vs target at full throttle. Nothing is written until
   you tick suggestions and press Apply, and the safety checks still run before saving. "Open in ECUxPlot"
   opens the selected log (or all loaded logs) in ECUxPlot, if it's installed.
   - *Boost control*: with N75 duty (ldtvm) and the PID terms (ldptv, lditv_w, ldrdtv, ldimx_w; ME7Info aliases BoostPID-P/I/D-Result and BoostPID-I-Max) logged, each
     full-throttle pull is summarized (rpm where it reached target, overshoot, swings across target, duty at
     95%+, I term stuck at its KFLDIMX limit) and charted over time. "Boost PID by rpm" averages error, duty and
     P/I/D per 250 rpm, and "Duty that held boost" shows the duty the car actually used to hold each boost
     level. The PID gain maps (LDRQ0DY, LDRQ1DY, KFLDRQ2, LDRQ0S, LDRQ1ST, UMDYLDR) are in the Boost control
     group, and "Scale map by %" changes a whole map (such as a gain) by the percentage you enter.
8. **Flash ECU**: reads and writes the ECU with NefMoto's open-source command-line flasher, `ecuflash`
   (GPL-3.0, [NefMoto/NefMotoOpenSource](https://github.com/NefMoto/NefMotoOpenSource), commit `cf72e23`). It is
   built by CI from that commit and shipped in the `flasher` folder next to the app as a separate program; none of
   its code is compiled into this app. Read ECU info, read/clear fault codes, read the ECU to a file, and write
   any 1 MB file you choose (changed sectors only, or the whole flash; ecuflash verifies the write). Every write first connects
   and reads the ECU's identification (like NefMoto) and stops if that fails; a full backup read is offered but
   not required. Before writing, the app checks the file's size and ID and runs ME7Sum,
   and shows any problems for you to decide on.
9. **Open NefMoto** with the saved file's path on the clipboard, to back up and then flash.
10. **Sensor and valve deletes** (Car setup panel): *EGT sensors removed* sets CDATS = 0, CDATR = 0 and
    CATR = 0 (EGT sensor/regulation diagnosis and closed-loop EGT regulation off; modelled EGT protection is
    unchanged). *N249 diverter valve removed* sets N249's two bits in ESKONF byte 5 to 11 ("diagnosis not active" per the Bosch
    function sheet, DEKON 40.10).
    Both are ordinary map edits: they show in the map list, are saved in profiles and can be turned back off.
    EVAP/N80 deletes are not offered.
11. **Switches** (Car setup panel), settings-only, following the S4wiki recipes:
    *MSR off* (CWMSRCAN bit 0), *ASR off* (NASNOTKL at maximum), *Anti-judder (ARMD) off at full throttle*
    (KFDMDARO 50 % pedal column = 100 % in every gear) and *Soft launch limiter* (you enter the launch rpm for NMAX
    and the redline for NMAXOG; VNMX 1.25 km/h, DNMAXH 50, ITNMXH 0, TMOTNMX -48 °C, TNMXH 655.35 s; NMAXF kept 300 rpm
    above the redline). Rev-limit checks use the higher of NMAX and NMAXOG. Gear detection (NVQUOT) and EGT sensor
    scaling are not switches: edit those maps in their group of the map list with your own values.
12. **MAF scaling** (Car setup panel or Tools menu): rescale MLHFM for a new housing (area ratio from the old and new
    inside diameters, or a %), or switch the sensor type between Hitachi (MLOFS 0) and Bosch (MLOFS 200 kg/h, S4wiki),
    optionally keeping the same airflow, and load the new sensor's curve from another .bin + .xdf or paste it as
    "volts airflow" lines (resampled to your MLHFM). Every MLHFM scale, including log suggestions and Scale map by %,
    scales MLHFM − MLOFS, not the raw curve.
13. **Log checks**: knock placed on KFZW or KFZW2 by logged cam state (fnwue), with pulls suggested only after
    repeated separate events; which limit set requested load on each pull (LDRXN/KFTARX via rlmxko_w and fldrrx_w,
    KFLDHBN via ldrlts_w, or the torque request); boost I-limit adaptations (ldimxa_0-4) and I-max vs held duty;
    ps_w above real boost (MAF over-scaled); MAF voltage and MAP sensor / ME7 pressure ceilings; injector duty by rpm;
    mibas over miszul and timing pulled beyond knock (zwbas vs zwout).

14. **Car setup page** (Car setup panel or Tools menu): one page for a car's modifications (injectors, MAF sensor type
    and housing, MAP sensor with your DSLGRAD/DSLOFS, throttle bore, 16-bit load axis, deletes, switches, soft launch
    limiter). Nothing is pre-filled. Save it as a `.carsetup.json` file and apply it to any 8D0907551M file; rescaled
    maps are rebuilt from stock, so applying it twice gives the same file. Turbos are not part of it.

15. **Cold start tuning** (Tools menu or panel): the start, after-start and warm-up maps in the order the ECU uses
    them (FKSTT, KFWKSTT, KFWKSTAB, KFWWNS, KFHSTT, FNSA, KFFWL, KFLAFWL, warm-up timing, idle after start, cold
    injection angle), each with its Bosch function sheet note. Scale a map by coolant temperature from "°C factor"
    pairs you enter (preview first, optionally only the part above 1.0); XDFs with `_0_A`/`_1_A` copies get every copy
    changed together. The ethanol box shows how much extra fuel the blend already gets through KRKTE. A cold start log
    check reports cranking time, flare, dips or stalls and the logged fuel error by coolant band, which you can copy
    into the factor box to review. No values are chosen for you.

16. **XDF corrections**: when a file is opened, known mistakes in the community 8D0907551M XDFs are fixed in memory
    (your .xdf isn't changed), for example KFTARX pointing at the reverse pedal map's rpm axis. Help > Corrections
    made to this XDF lists them.

17. **Rpm / load axes everywhere** (Tools menu or panel): raise the rpm or load range of every map at once. All
    stored rpm or load axes are listed with the maps that read them; breakpoints above "From" are spread so the top
    lands on your new maximum, and every map is re-interpolated (values above the old top hold the old top value
    until you tune them). Stock load axes are 8-bit and stop at 191.25%; only KFZW, KFZW2 and KFZWMS with the 16-bit load axis
    patch (and a few 16-bit axes) go higher, and those that can't are listed with the reason.

18. **Live view** (toolbar "● Live view", or Logging menu): runs ME7Logger in the background and highlights, a few
    times a second, the cell the engine is using on the open map (filled green) and the neighbors it interpolates
    with (green outline), on the table and the graph. The status bar shows the live axis values and the value read
    from the map. Axes are matched to logged variables by units (rpm -> nmot_w, load -> rl_w, ...); if a variable
    is missing it says which. Read only: maps can't be changed in the running ECU (ME7.1 reads them from the
    soldered flash chip), so edits still go in by flashing. The live session is kept as a log.

16. **Projects** (Projects menu): a project remembers the base file, XDF, every edit (stored like a profile, the base
    file is never changed), the car setup, the map you were on, loaded logs and tool settings. It saves itself a
    couple of seconds after each change and when the app closes, and the last project reopens at startup. Projects
    live in Documents\ME7 Workshop\Projects as `.me71project.json` files.

17. **Look and graphs**: a dark theme across every window, heat-colored map tables (low blue to high red; changed
    cells get an amber outline and bold text), and a graph under each map: curves as lines (yours over stock,
    dashed), two-axis maps as a 3D surface you rotate by dragging or as one line per row. Cells picked in the table
    are marked on the graph; hover a point to read it.

18. **Map editing tools** (Edit and Compare menus, toolbar above the table), modelled on TunerPro: select cells and
    set, add, change by %, interpolate along rows, columns or the whole block (using the axis breakpoints), or smooth
    them; extend a selection to whole rows or columns; undo/redo every change (Ctrl+Z / Ctrl+Y), with each step written
    to a change log next to the project; copy cells to Excel and paste blocks back (Ctrl+C / Ctrl+V); load up to four
    compare files read with your XDF and show the difference or their values (Ctrl+1-4), copy cells across and list
    the maps that differ; show logged data on maps (samples per cell, optional average of a logged value);
    drag points on line graphs; overlay another map of the same size on the graph; export a map or all changed maps
    to CSV.

19. **Saving**: the Save button explains what is stopping a save (unacknowledged safety warnings, a missing
    checksum tool, nothing changed yet, or a blocking safety error) instead of staying greyed out.

## Layout

- **Menu bar**: File (open, save, profiles), ECU (flash), Logging (logs, PID helper), Tools (2-step, throttle
  body, injectors, scale/revert map), Settings (linked maps, KFZW mirroring, tool locations).
- **Toolbar**: the everyday buttons: open, save, flash, logs, PID helper, profiles.
- **Car setup panel** (left): MAP sensor, load axis, sensor/valve deletes, tool buttons and the linked-map switches.
- **Find map** box above the map list filters by name or by what a map does (e.g. "boost", "injector").
- **Map list**: every entry in the definition is sorted into its tuning area (boost control, fueling, timing, cold
  start, idle and torque, cams, diagnostics...) from its XDF category, Bosch function and name. Core tuning maps are
  marked ★ and listed first in each area; "★ only" hides the rest. Anything that fits no area goes to "Other maps",
  sorted by the XDF's own categories (Bosch function codes such as PROKON get an English name).
- **Installed in this file** (Car setup panel): shows whether the open file already has the 2-step / no-lift shift
  code, the 16-bit load axis, the 5120 MAP sensor patch, the deletes and the simple switches; "other version?" means
  the bytes are changed but not with this app's version. Entries that point at the same data as a
  core map, code-patch entries and the launch-control settings are left out. Changes to these maps are listed in the
  safety checks. German descriptions get a rough word-for-word English line.
- **Bosch function sheets**: map descriptions, the Bosch function and its PDF page come from two sheets: the
  S4wiki-hosted English ME 7.3.1H sheet (Alfa 2.0, non-turbo) and the owner-supplied German ME7.1 Funktionsrahmen for
  the Audi 1.8T 132 kW turbo, used first for boost control (LDRPID, LDRLMX, LDTVMA, LDOB), the pressure sensors, EGT
  control and other turbo functions. 1.8T descriptions of maps in the XDF were translated to English; other German text
  gets a rough word-by-word translation. Help > About the Bosch function sheets lists how the 1.8T differs from the 551M.
- **How ME7 works**: Help > How ME7 works explains the torque-based structure (torque requests, air and spark paths,
  physical models, torque monitoring), summarised from Bosch's SAE paper 980801, with a one-line note on maps such as
  KFMIRL, KFMIOP, KFZWOP and LDRXN.
- **What a change affects**: from the function sheet's parameter and signal tables, each map shows which Bosch
  function reads it, which signals that function computes (with their ME7Logger names) and which other functions use
  them. Tools > Change impact report does this for every edit at once and lists the signals to log.
- **Axis editing** (Edit axes..., or typing into an axis entry): ME7 stores each axis once and every map pointing at
  it shares it, so all of those maps are listed and, by default, re-interpolated onto the new breakpoints so they keep
  their values at every rpm/load point inside the old range. Axes must keep rising. Axis changes are saved in profiles
  and listed in the safety checks.
- **Logs from a 5120 car**: when ambient pressure reads about half its real value (a 5120-patched ECU logged with an
  unpatched logger definition), every pressure is doubled before analysis and the log notes it. Boost and load
  shortfalls are only counted after the turbos spool, and a request that suddenly drops isn't counted as overshoot.
- **Help** menu: Getting started (the usual order of work) and Map names and terms (how Bosch names are built, signal
  names, units).
- Definitions that name LDRXN "LDRXN_1_A" (e.g. the 2019 community 8D0907551M XDF) are handled automatically.

## Setup

1. Download the latest build from this repository's **Releases** (`ME7Workshop-win-x64.zip`, run `ME7Workshop.exe`), or build
   it yourself with the .NET 8 SDK on Windows: `dotnet publish src/Me71Tuner.App -c Release -r win-x64`.
2. Checksums are built in: **ME7Sum** (BSD, [nyetwurk/ME7Sum](https://github.com/nyetwurk/ME7Sum), commit `7dd221c`)
   is built by CI and shipped in the `tools` folder next to the app, and the app uses it automatically. Keep the
   zip's folders together. *Set ME7Sum location* is only a fallback if `tools\me7sum.exe` is missing.
3. Install the **NefMoto ECU Flasher** and set its location (toolbar: *Set NefMoto location*).
4. Get the stock file and definition for your software version. S4wiki hosts both:
   [stock files](https://files.s4wiki.com/stock/) and [definitions](https://files.s4wiki.com/defs/).

ECU images and definitions are not stored in this repository.

## Project layout

| Path | What it is |
| --- | --- |
| `src/Me71Tuner.Core` | XDF parsing, reading and writing map values, the essential-maps list, safety checks, the checksum gate |
| `src/Me71Tuner.App` | The WPF desktop app |
| `tests/Me71Tuner.Core.Tests` | Unit tests on a synthetic image. Set `ME71_STOCK_BIN` and `ME71_XDF` to also check a real stock file |

## Building and testing

```
dotnet test tests/Me71Tuner.Core.Tests
dotnet build src/Me71Tuner.App        # Windows only
```
