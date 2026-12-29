# 7A performance and reliability audit

## Baseline and proposed work

Revision 9974ea3, Intel macOS, SDK 10.0.405. Release with warnings treated as errors succeeded. Core passed 311 tests and App passed 169. No hardware trace, Windows CPU sample, timing distribution or long-session memory series was supplied. Existing tests exercise slide coalescing, cancellation, cursor deadlines, contact snapshots, overlay expiration, live sync, crash recovery and bounded recent output. Test duration is not a performance baseline.

| Path inspected | Existing safeguards | Risk and proposed check |
|---|---|---|
| RawTouchpadReader.OnMessage → GetRawInputData → cached HidTouchpad.ReadField → TouchpadReportReader.Process | Ordered reports, count/scan checks, 250 ms continuation limit, per-device state | Even live control constructs discarded raw events. Each frame creates a list and a hash set for contact IDs. Benchmark synthetic one-, two- and three-contact reports before changing allocation. Keep descriptor parsing and ordering intact. |
| LiveSlideControl → PadXEngine.ProcessFrame → recognizer, profile and binding resolution | Foreground identity cached off-thread, immutable landing context, existing pause and cursor deadlines | Input invokes gesture subscribers synchronously. First-slide, device and error messages can block on redirected output. Capture mode serializes JSON and writes files inside the callback. Test ordered background writes with a stalled sink and an explicit capture failure boundary. |
| SlideActionRunner → WindowsLevelControls or WindowsGestureActions | Device, shortcut and clipboard work on one worker. One signal per slide retains cumulative deltas. Cancellation releases the cursor independently. | Across gestures the channel and outstanding set have no limit. Stall the first control, enqueue completed slides, measure depth and cancellation, bound admission without evicting accepted work. |
| DiagnosticPublisher ↔ TouchMonitor | Latest sample, 32 transitions, current-user named pipe, one UI dispatch per acknowledgement, 33 ms visible and 500 ms hidden intervals | Either timeout permanently ends diagnostics. WaitAsync can abandon pending reads. Exercise EOF, reconnect, generation safety and teardown under a blocked dispatcher. Keep clipboard and touch pipes separate. |
| Desktop ↔ managed Reader | Serialized control requests, revision and pause acknowledgements, 120 output lines, READY gate, bounded crash backoff | Exercise restart churn and stale callbacks. Preserve stdin EOF ownership and never shed control replies. |
| LevelOverlayHost, WindowsClipboardHost, WindowsCursorLock | One lazy level window and resettable timer, latest feedback buffer, separate hook thread and 250 ms deadline | Clipboard notice windows and timers are created per failure outside host teardown. Inspect repeated notices, hide, disposal and process handle trends. |
| App, DesktopInstance, DesktopSession and configuration | Singleton navigation, scoped activation handles, explicit tray disposal, serialized background saves and unsubscribe paths | Test repeated restores and configuration swaps. Observe UI latency and private bytes over 30 minutes on Windows. |

Core Audio releases endpoint, property store, device and enumerator COM references. WMI rows, results and queries have disposal paths. Clipboard content stays in the desktop selection session. Input has no network, synchronous WPF dispatch, hardware action calls or configuration serialization in the steady-state frame path. Native device discovery still runs synchronously on first sight. Fixture benchmarks cannot establish driver cost, COM cleanup, hook behavior or WPF responsiveness.

## Reproducible portable measurements

Run from the root with .NET 10. For the baseline, copy only tools/PadX.Perf into a separate clean checkout of 9974ea3. No user files or hardware are used. The harness inspects the same private outstanding set in both revisions while the only worker is deliberately blocked.

```sh
dotnet build -c Release tools/PadX.Perf
for i in 1 2 3; do
  DOTNET_TieredCompilation=0 dotnet tools/PadX.Perf/bin/Release/net10.0/PadX.Perf.dll
done
```

Intel macOS, .NET SDK 10.0.405, three separate processes per revision. Each path warmed up for 10,000 operations and measured 100,000 with Stopwatch. Tiering was disabled for these comparisons after an exploratory run showed order-sensitive warmup. Numbers are medians of three rates and three within-run 95th percentiles. Allocation is managed bytes per operation on the calling thread. Timer overhead and host load are included. These are short microbenchmarks, without HidP, Windows message delivery, device access, WPF or real time pacing.

| Synthetic workload | Baseline → updated operations/s | Baseline → updated p95 µs | Baseline → updated B/op |
|---|---:|---:|---:|
| One contact, portable bit decoder | 2,153,483 → 2,680,527 | 0.91 → 0.47 | 512 → 352 |
| Two contacts | 1,553,179 → 1,914,238 | 1.04 → 0.68 | 512 → 352 |
| Three contacts | 1,356,396 → 1,569,864 | 1.18 → 0.87 | 512 → 352 |
| Engine, V2 practice slides on prebuilt frames | 984,339 → 1,083,331 | 1.49 → 1.40 | 946.6 → 646.1 |
| Raw capture JSON to null writer | 552,375 → 506,972 | 2.37 → 2.61 | 664 → 664 |

Every engine run emitted 90,000 events including warmup. JSON serialization stayed unchanged and varied between runs. Its measured cost motivated moving it off the callback. No end-to-end capture speedup is inferred. No working-set, idle CPU or native latency claims follow from managed allocation counts.

The blocked-open experiment retained 10,000 of 10,000 completed gestures at baseline, and 32 after admission control. Cancellation limited device opens to one in both. The artificial burst demonstrates a capacity failure mode, not typical human input.

## Applied changes and boundaries

- Contact reassembly tracks IDs 0–63 in a bit mask with a lazy set for larger values. The serial recognizer swaps reusable down-ID sets only after validating and resolving the frame. Raw control skips raw event wrappers. Capture retains report byte ownership, timestamps and order.
- A single writer drains up to 2,048 queued capture events. Overflow or writer failure stops capture and returns an error rather than silently producing a discontinuous replay. Accepted records drain in order on normal shutdown. A permanently hung disk can delay an explicit capture drain. User-requested capture files remain full fidelity and grow until Ctrl+C. Monitor free space.
- Optional console output has 256 slots, nonblocking admission, and a one-second shutdown grace period. A failed sink closes the queue. Live control acknowledgements, READY and configuration messages use the original reliable stream outside the per-report path. Desktop diagnostics retain 120 lines. Transition history drops the oldest above 32 and counts drops. No clipboard payload goes through metrics.
- The action ceiling of 32 includes in-flight work. Under extreme overload a new gesture is declined as a unit and the first rejection is logged. Accepted actions stay ordered. Movement within an accepted slide continues to coalesce through its existing single signal. Cancellation, cursor deadlines and final movement remain independent of admission. A hung native device call can still require a Reader restart.
- Touch diagnostics reconnect on the same session name after EOF or timeout. Only one UI dispatch awaits acknowledgement. The desktop applies a three-second cancellation deadline and Reader bounds each exchange at four seconds. Preview resets on disconnect. Old generations cannot overwrite new sessions. Delivery during disconnection is best effort. Clipboard exchanges also cancel underlying reads and writes. The desktop now owns one clipboard failure notice and stops its timer on close or host teardown.
- Reader PERF samples are opt-in, process-local cumulative measurements every ten seconds. Timers stop with the Reader. The dashboard's bounded history can overwrite old samples. See [Windows verification](windows-7a.md). No telemetry, dependencies, settings migration or UI redesign were added.

## Validation record

Both Release solution builds used `dotnet build PadX.sln -c Release --disable-build-servers -m:1 -warnaserror` and the matching `dotnet test PadX.sln -c Release --no-build --disable-build-servers -m:1`. Final result on Intel macOS was 320 Core and 173 App tests passed, zero failed or skipped and zero compiler warnings or errors. The 13 additions passed three more isolated runs. They exercise overload and cancellation, recording failures, high IDs, repeated overlays at the feedback-buffer boundary, 100 live edits, 100 restarts, 200 tray cycles and actual local named pipes with fake dispatchers. V2 example and schema validation, Reader help, synthetic replay and whitespace checks passed. No Windows session, touchpad, native overlay or long-running memory measurements were available.
