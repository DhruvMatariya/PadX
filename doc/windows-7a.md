# PadX 7A Windows performance verification

## Prepare

Use a normal Windows x64 account, an actual Precision Touchpad and a stable power plan. Save work, keep audio at a safe level and record Windows build, touchpad model, CPU, logical processors, RAM, power source and display configuration. Exit any existing PadX from the tray first. Keep the same settings and test conditions for comparisons. Use harmless test clipboard entries. Never send clipboard contents or raw logs with private data.

Place PadX-7A-win-x64.zip in Downloads. Use a fresh destination and run in PowerShell.

```powershell
$root = "$env:LOCALAPPDATA\PadX Audit 7A"
Expand-Archive "$env:USERPROFILE\Downloads\PadX-7A-win-x64.zip" -DestinationPath $root
$env:PADX_PERF = '1'
Start-Process "$root\PadX.App.exe"
Remove-Item Env:PADX_PERF
```

The variable is inherited by this desktop and its Reader children. Exit and relaunch normally to disable. Verify one desktop and one Reader in Task Manager. Open Dashboard, check READY and touchpad connection, then Refresh Reader output. After ten seconds look for PERF. Use a normal launch without sampling as a control.

## Collect comparable measurements

In Task Manager → Details, select CPU, CPU time, working set, commit size, handles, threads, GDI objects and USER objects. Record each process separately. Use Resource Monitor (resmon.exe) for average CPU and disk activity. In Performance Monitor (perfmon.exe) add Process counters for both PadX instances, including ID Process, Private Bytes, Handle Count and % Processor Time. Divide raw process percent by logical processor count for comparison with Task Manager. A PID change starts a new series.

For a local CSV, paste this in a separate PowerShell window. It samples for 55 minutes at five-second intervals. Stop with Ctrl+C after the last observation if needed. CPU is cumulative process seconds. For each PID, divide the difference between two samples by elapsed seconds and logical processor count, then multiply by 100. Avoid comparing across restarts.

```powershell
$csv = Join-Path $env:TEMP ("PadX-" + (Get-Date -Format yyyyMMdd-HHmmss) + ".csv")
$csv
$end = (Get-Date).AddMinutes(55)
while ((Get-Date) -lt $end) {
    Get-Process -Name PadX.App,PadX.Reader -ErrorAction SilentlyContinue |
        Select-Object @{n='Time';e={(Get-Date).ToString('o')}},ProcessName,Id,CPU,
            WorkingSet64,PrivateMemorySize64,HandleCount,@{n='Threads';e={$_.Threads.Count}},
            @{n='LogicalProcessors';e={[Environment]::ProcessorCount}} |
        Export-Csv -Path $csv -Append -NoTypeInformation
    Start-Sleep -Seconds 5
}
```

PERF is cumulative since Reader startup. Record samples promptly from Dashboard. wm counts handled input messages, reports counts HID reports and frames counts selected frames passed to the engine. Divide differences by elapsed seconds for throughput. inputUs measures mean message processing including decoding and callbacks. engineUs measures ProcessFrame including synchronous subscribers. ackUs measures pipe write through reply including desktop dispatch when visible. These exclude OS queue delay before WM_INPUT, physical action completion and presentation latency. Zero counts mean no samples. Compare within the same PID. For a phase mean subtract the two products of mean and count and divide by the count difference. outstanding is a point sample. rejected, historyDrops and logDrops are cumulative. Overlay create, update, hide and close count host operations. The last sample on termination may disappear with the child. Use handle trends to cross-check disposal.

## Timed checklist

1. **Fresh launch.** Check the existing theme, sidebar, settings, tray, connected device, saved profile and live sync. Warm up for one minute. Record starting private bytes, working set, handles, threads and CPU.
2. **Five minutes idle.** Leave Dashboard visible and hands off. Compare minute one and minute five. Note unsolicited redraws, growing logs or disk activity.
3. **Five minutes continuous movement.** Alternate one-finger slides, reversals, two-finger scrolling and three-finger gestures. Use fresh contacts after cancellation. Check recognition, cursor release, no stuck keys, no unintended hardware changes and correct active-profile actions. Record throughput and PERF deltas.
4. **Five minutes live diagnostics.** Open Test Touchpad. Check trails, transitions, stale-frame handling and responsiveness while moving, resizing and navigating. Switch between Live and Configuration Test. Confirm preview prevents actions. Exit the test before checking actual overlays.
5. **Five minutes hidden.** Close to tray. Continue occasional gestures. Compare desktop CPU and memory with visible diagnostics. Verify unchanged PIDs and approximately two replies per second hidden versus up to about 30 visible. Restore and confirm fresh diagnostics.
6. **Lifecycle stress.** Perform 20 minimize/restore cycles and 20 navigation rounds. Make and revert ten harmless settings changes. Verify Reader sync, no duplicate windows and no growing handle trend. Restart Reader ten times, waiting for READY each time. Check the previous PID disappears, diagnostics return, and practice and pause remain correct.
7. **Overlay stress.** With on-screen widgets enabled, perform 50 short alternating level gestures. Allow each widget to expire periodically. Check the UI remains responsive and one level window is reused per Reader. Repeat clipboard open/cancel, selection and unavailable-history notices. Verify notices dismiss and hooks release. Record handle counts after one idle minute.
8. **Extended run.** Keep the same Reader running at least 30 more minutes. Alternate hidden idle and short gesture sessions. Compare minutes 0, 5, 15 and 30 in the same visibility state. Extend the CSV run if needed. Exit through the tray during an active session. Confirm both processes, overlays, tray icon and cursor restriction disappear.

## Initial investigation targets

These are engineering goals. Record actual results separately. Investigate sustained normalized CPU above 1% per process at idle or 5% per process during gestures, repeated UI stalls above 100 ms, mean message handling above 2 ms, mean visible acknowledgements above 33 ms, rejected actions under ordinary use, or a queue that fails to drain. Investigate private bytes growing more than 20 MiB after warmup over 30 minutes or repeated handle growth without a plateau. Repeat after idle and compare against an uninstrumented run before diagnosing a leak.

| Phase and PID | CPU average / peak | Private MiB start / end | Handles start / end | PERF and UI observations |
|---|---|---|---|---|
| Visible idle | Pending | | | |
| Movement | Pending | | | |
| Live diagnostics | Pending | | | |
| Hidden | Pending | | | |
| Lifecycle and overlays | Pending | | | |
| Extended run | Pending | | | |
