# PortalLister (Sky-To-Ro bridge prototype)

Console app that finds every Skylanders portal on USB (HID vendor 0x1430, product 0x0150),
prints each portal's model ID, lights each one a different colour, and prints every figure
added or removed with its character ID, variant and tag serial.

## Build (Windows, .NET 8 SDK)

    dotnet publish -c Release -o out

## Run

    out\PortalLister.exe --seconds 60
    out\PortalLister.exe --verbose      # also prints every raw USB report

Output is also saved to `portal-log.txt` next to the exe.

Character names in `Names.cs` are from memory and unverified; the raw ID is always printed.
