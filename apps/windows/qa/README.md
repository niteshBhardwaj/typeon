# Windows timing checks

Build the Release x64 solution and the Word checker from the repository root.

```powershell
dotnet build .\apps\windows\TypeOn.slnx -c Release
.\apps\word\build.ps1
.\apps\windows\qa\Build-DesktopProbe.ps1
```

Close other TypeOn instances and keep the synthetic editor in the foreground during each run. Use a new output directory for each run and the same power setting, display, DPI and desktop theme when comparing results.

```powershell
.\apps\windows\qa\Measure-Typing.ps1 -OutputDirectory .\docs\desktop-build-plan\.workflow\typing-run
.\apps\windows\qa\Measure-Review.ps1 -OutputDirectory .\docs\desktop-build-plan\.workflow\review-run
```

The typing run alternates checking off, on, on and off on the same native field. The editor timestamps synthetic input, receipt of the character and the new glyph pixels. With the desktop probe built, capture uses DXGI's desktop presentation timestamps. Check counts of coalesced frames before using the first-match times. The fallback records GDI observation intervals. The assistant trace records the engine and underline paint using the same performance counter. Read counts confirm the intended mode. [Desktop frame timestamps](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ns-dxgi1_2-dxgi_outdupl_frame_info)

The review run enables the field badge by turning off the floating launcher in its isolated profile. It uses real badge clicks and Escape with a separate multi-worker proofreading workload. It compares the selected suggestion's pixels to a warm reference and saves the focus-restoration trace. The first-readable measure requires at least 90% of the reference glyph edges to retain a 4.5:1 luminance ratio. An exact match is recorded separately when the sampler sees it. Pass a verified PresentMon console executable to `-PresentMon` for an additional graphics trace. Live ETW access depends on the Windows user's permissions. [Intel PresentMon console options](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md)

The optional DXGI probe also measures a 150-position translation of the real card after the click trials. A high-resolution timer uses DWM's vertical blank timestamp and refresh period to request one physical pixel of movement per refresh. The fixture identifies each visible position from the suggestion's glyphs and saves both submission and presentation timestamps. Compare presentation gaps against the measured display interval, check that the load spans the sweep, and account for unobserved positions and coalesced captures. [DWM refresh timing](https://learn.microsoft.com/en-us/windows/win32/api/dwmapi/ns-dwmapi-dwm_timing_info) · [Desktop frame timestamps](https://learn.microsoft.com/en-us/windows/win32/api/dxgi1_2/ns-dxgi1_2-dxgi_outdupl_frame_info)

Pass `-WithoutAppTrace` to measure the same work with TypeOn's diagnostic file writing disabled, as in a normal launch. The external fixture still records the frame timestamps and checks editor focus after every dismissal.

Pass `-AppPath` to use a published or installed candidate for either timing run. `-ExcludedApps` adds executable names to the fixture session’s exclusions.
Pass `-WaitForFixtureFocus` if the desktop needs time to bring the synthetic editor to the foreground. Measurements start after the editor has focus.
