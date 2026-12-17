# ME7.1 Tuner

A focused Windows tuner for the Bosch ME7.1 **8D0907551M** (2001 Audi S4 2.7T, 6-speed manual).
It shows only the ~30 maps needed to tune the car, checks edits against safety limits, and refuses to
save a file unless its checksums have been corrected and verified. Reading and writing the ECU stays in the
free [NefMoto flasher](https://github.com/NefMoto/NefMotoOpenSource).

> **Use at your own risk.** A bad file or a bad write can leave the ECU unable to start the car, and
> aggressive boost, timing or fuel changes can destroy the engine or turbos. Always keep a full read of your
> ECU, have a boot-mode recovery setup ready before the first flash, and confirm every change with logs.

## What it does

1. **Open** a stock 1 MB read of your ECU and the matching TunerPro `.xdf` definition for that exact software
   version (for example `8D0907551M-0002`). The app refuses files that aren't an 8D0907551M, and definitions
   made for another software version.
2. **Checks the stock file's checksums** with ME7Sum. A file that doesn't pass is refused, because some
   previously tuned files leave checksums wrong on purpose.
3. **Edit** only the essential maps, grouped as load and boost request, boost control, fueling, timing,
   limiters and sensor scaling. Changed cells are highlighted; hover a cell to see its stock value.
4. **Safety checks** run after every edit. Warnings (more timing than stock, load past 191%, boost past what
   the stock MAP sensor can read, leaner than stock, raised rev limit, KRKTE changed without TVUB) must be
   acknowledged. Errors (a decreasing MAF curve, NMAXF less than 300 rpm above NMAX, bytes changed outside the
   essential maps) block saving.
5. **Save** a new file. The app corrects checksums with ME7Sum into a temporary copy, checks that copy again,
   and only then writes it to the name you chose. The stock file is never overwritten.
6. **Open NefMoto** with the saved file's path on the clipboard, to back up and then flash.

## Setup

1. Download the latest build from this repository's **Actions** tab (artifact `Me71Tuner-win-x64`), or build
   it yourself with the .NET 8 SDK on Windows: `dotnet publish src/Me71Tuner.App -c Release -r win-x64`.
2. Download **ME7Sum** for Windows from its [releases page](https://github.com/nyetlabs/ME7Sum/releases/latest)
   and set its location in the app (toolbar: *Set ME7Sum location*). Saving is disabled until this is set.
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
