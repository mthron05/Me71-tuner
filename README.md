# ME7 Workshop

A base file builder for the Bosch ME7.1 **8D0907551M** (the 2.7T twin-turbo ECU, manual-gearbox software), on any
car. It adds patches and hardware setup to an ECU file and saves it with corrected, verified checksums. Map tuning
is done in TunerPro; reading and writing the ECU is done with your own flasher (for example NefMoto).
Nothing in it assumes a particular car's hardware: everything is entered by you.

> **Use at your own risk.** A bad file or a bad write can leave the ECU unable to start the car. None of the
> patches have been tested on a running car by this project. Keep a full read of your ECU and have a boot-mode
> recovery setup ready before the first flash.

## What it does

1. **Open** any 1 MB ME7.1 file and the matching TunerPro `.xdf`. Only a wrong file size is refused; no ECU ID,
   another part number, a version that doesn't match the definition, or failing checksums are warnings you can accept.
   Known wrong entries in community XDFs are corrected (Help > Corrections made to this XDF).
2. **Installed in this file** lists the patches and switches already in the file (2-step / no-lift shift, 16-bit load
   axis, 5120, deletes, switches), and whether each was in the file or added now.
3. **Hardware**: MAP sensor (3 or 4 bar adds the 5120 patch and fills in DSLGRAD/DSLOFS for the Bosch part), 16-bit
   ignition load axis (KFZW/KFZW2/KFZWMS above 191%), injectors (KRKTE calculator, E85 / ethanol content), MAF housing
   or Hitachi/Bosch sensor (MLHFM/MLOFS scaling), throttle body size (KFMSNWDK/KFWDKMSN/WDKUGDN; the stock bore starts at 70 mm, the B5 S4 size owners report), and rpm/load axes
   everywhere (raise the range of every map at once, every map re-interpolated).
4. **Patches**: setzi62's 2-step / no-lift shift (S4wiki). It needs the later-style coil driver.
5. **Removed parts**: EGT sensors, N249 diverter valve. **Switches**: MSR off, ASR off, anti-judder off at full
   throttle, soft launch limiter.
6. **Car setup page**: all of the hardware on one page, saved as a `.carsetup.json` file you can apply to any base file.
   Applying twice gives the same file, and nothing is written if any part can't be installed.
7. **Changes** lists every map, axis and patch that differs from the file you opened; *Start over* drops them all.
   Safety checks block saving on errors and need a tick for warnings.
8. **Save** a new file. ME7Sum corrects the checksums in a temporary copy, checks it again, and only then writes the
   name you chose. The file you opened is never overwritten.
9. **Fix checksums** (toolbar or File menu) checks any 1 MB file, for example one saved from TunerPro, and writes a
   corrected copy that ME7Sum has verified again.

Then open the saved file in TunerPro with the XDF for this software version. With the 5120 patch, use the XDF's
"5120" entries for pressure maps (the plain entries read at half the real value). With the 16-bit load axis, edit the
XDF's 16-bit axis entry.

## Setup

1. Download the latest build from this repository's **Releases** (`ME7Workshop-win-x64.zip`, run `ME7Workshop.exe`), or build
   it yourself with the .NET 8 SDK on Windows: `dotnet publish src/Me71Tuner.App -c Release -r win-x64`.
2. Checksums are built in: **ME7Sum** (BSD, [nyetwurk/ME7Sum](https://github.com/nyetwurk/ME7Sum), commit `7dd221c`)
   is built by CI and shipped in the `tools` folder next to the app, and the app uses it automatically. Keep the
   zip's folders together. *Set ME7Sum location* is only a fallback if `tools\me7sum.exe` is missing.
3. Get the stock file and definition for your software version. S4wiki hosts both:
   [stock files](https://files.s4wiki.com/stock/) and [definitions](https://files.s4wiki.com/defs/).

ECU images and definitions are not stored in this repository.

## Project layout

| Path | What it is |
| --- | --- |
| `src/Me71Tuner.Core` | XDF parsing, reading and writing map values, patches, car setup, safety checks, the checksum gate |
| `src/Me71Tuner.App` | The WPF desktop app |
| `tests/Me71Tuner.Core.Tests` | Unit tests on a synthetic image. Set `ME71_STOCK_BIN` and `ME71_XDF` to also check a real stock file |

## Building and testing

```
dotnet test tests/Me71Tuner.Core.Tests
dotnet build src/Me71Tuner.App        # Windows only
```
