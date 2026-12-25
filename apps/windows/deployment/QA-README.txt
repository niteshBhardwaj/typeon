TypeOn offline QA kit for Windows x64
Extract the complete Kit folder to a local drive. Use a fresh Windows test
session with the desktop unlocked. Close TypeOn and the test editor first.
This unsigned test build includes its runtimes. No sign-in or network needed.
From the Kit folder in 64-bit Windows PowerShell 5.1, run

powershell.exe -NoProfile -File .\Test-TypeOnSmokeKit.ps1

Save the console results. The kit checks shell icon registration and switches
between two synthetic API models without contacting either provider.
Both themes also exercise Fix all, Undo, offline Ask and keyboard navigation
in the More dropdown in the bundled test editor. The console prints the temporary folder
containing popup screenshots and diagnostic traces from synthetic text.
A pass on a development PC is not a clean-PC result.
Optional interactive checks use a fresh output directory for each run.

powershell.exe -NoProfile -File .\Test-TypeOnHardware.ps1 -Check Touch -OutputDirectory "$env:TEMP\TypeOn-Touch"
powershell.exe -NoProfile -File .\Test-TypeOnHardware.ps1 -Check Pen -OutputDirectory "$env:TEMP\TypeOn-Pen"

Follow the prompts. Use the actual finger or stylus and confirm only what
you observe. Synthetic input does not count. Other Check values include
Displays, Idle, NVDA and JAWS. Start the named reader first for speech checks.
Record Windows version, hardware, display scales and results alongside logs.
