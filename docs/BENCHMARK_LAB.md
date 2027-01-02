# Benchmark Lab

Measures this PC with real workloads and shows whether a change made it faster or slower. Everything stays on this PC. Nothing runs unless you start it, and no driver, service or other program is installed.

The code is in `src/Amethyst.Core/Benchmark/`, the pages in `src/Amethyst.App/Pages/Benchmark/`.

## State of each part

"Checked with" says what has actually been run. **No workload has been run on real hardware at full length yet**, so no speed, score or accuracy may be claimed in release notes until the last column is done.

| Part | Implemented | Checked with | Needs real hardware for |
| --- | --- | --- | --- |
| CPU: single, all threads, compression, random memory updates, sustained | Yes | Known answers of each piece of work, wrong answers, cancelling | Spread between runs, processors with two kinds of core, more than 64 threads |
| Memory: bandwidth, latency | Yes | The read, write, copy and pointer chain on 64 KB | Plausibility against another tool, processors with stacked cache or several chiplets |
| Storage: sequential, random, blocks, sustained write | Yes | A made-up drive: write limits, closing after errors, refusals | The real file and its removal, rates against another tool, SATA and hard disks |
| GPU: rendering, compute, video memory, frame pacing, sustained | Yes, Direct3D 11 | Windows' software renderer, tiny sizes | Every real card and driver; AMD, Intel and laptops with two cards in particular |
| Responsiveness and latency | Yes | Nothing beyond compiling | Everything |
| Game captures: import | Yes | Sample PresentMon, CapFrameX and generic CSV and JSON text | Files from current versions of each program |
| Game captures: recording | Yes | The command line and the file reader | Recording itself, and that official PresentMon files carry the signer Amethyst expects (Intel Corporation) |
| Sensors | Yes | Made-up readings, missing and failing sensors | Every real sensor |
| Sessions, comparisons, exports, sharing file | Yes | Automated tests | |
| Online comparison | No | | Only the sharing file exists. There is no server or account |

### Not available

- **Processor temperature.** Windows has no dependable source, and reading the sensor takes a kernel driver. Shown as unavailable. Package power is shown where Windows has an energy meter for it.
- **Temperature, power, clock and fan of AMD and Intel graphics cards.** NVIDIA's come from `nvml.dll`, part of its driver, which is only read. Other makers' are unavailable; use and memory come from Windows.
- **Effective memory speed** is what the firmware reports. It isn't measured.

## How a run works

1. The hardware, driver versions, power plan, displays and applied tweaks are read, and the PC is checked for load, heat, battery power and full-screen programs. Warnings are shown first and saved with the results.
2. Each test runs in a process of its own, `AmethystToolkit.exe --bench-worker`, which gets one test as JSON and answers with progress and a result. If it crashes, hangs or a driver resets, only that test fails. It ends with the app.
3. Sensors are read once a second in the app. A missing sensor is left out, never stored as zero.
4. The session is saved after every test, so a crash or power cut keeps what was finished. Such a session is shown as interrupted.

Only one benchmark runs at a time on a PC, in any Amethyst window, and not while PC Checker scans.

## Scores

Processor and rendering tests have a score so that one number can be followed. 1,000 points is a fixed, arbitrary amount of work per second: 2,000 integer and 5,000 floating-point units, or 10 billion pixels and 1 billion triangles. It isn't comparable with any other benchmark, and a graphics score isn't a frame rate. Other tests show their own units only.

## Deciding whether something changed

- With at least three sessions on each side, each session counts once, with its average. The difference and its 95% confidence interval come from Welch's t-test. Only this can say **Improved** or **Got worse**.
- With fewer, the repeats within the sessions are used at 99%, and the strongest answer is **Probably improved** or **Probably got worse**, as repeats share the conditions of one moment.
- Fewer than three values on a side, or an interval that includes no change, is **Inconclusive**.
- A difference below the test's threshold is **Too small to call**, however steady it was. The thresholds (1 to 5%, `NoisePercent` in `BenchCatalog`) are cautious starting values, not measurements. They should be set from repeated runs on several PCs.
- Many results are judged at once, so one in about twenty can be off by chance at 95%. Look for results that agree.

Different hardware is never compared. Tests with different settings or versions get no verdict. A different power plan, driver, Windows build or display is pointed out.

## Storage safety

- The test file is new, has a random name in `AmethystBenchmark` on the chosen drive (the temporary folder on the Windows drive), and can't replace an existing file. Windows deletes it when it is closed, even after a crash.
- The most a test will write is calculated beforehand, shown, confirmed and enforced.
- It refuses failing drives, read-only ones and those that would be left with too little space. Network and removable drives aren't offered.
- The sustained write is in no built-in profile and has its own warning.

## Recording games

Amethyst uses [PresentMon](https://github.com/GameTechDev/PresentMon) (MIT licence, Intel), which isn't included. You choose the file, and Amethyst runs it only if its signature is valid and Intel's. Windows lets only administrators and members of Performance Log Users read frame times, so there is usually a prompt. Without PresentMon, captures from other programs can be imported.

1% and 0.1% lows are the average frame rate of the slowest 1% and 0.1% of frames. Other programs may use percentiles, which give other numbers. They need at least 100 and 1,000 frames.

## Why it isn't written in Rust

The rest of the app is .NET, and a second toolchain would have to be built, signed and updated for a few hundred lines. The workloads are C# compiled straight to optimised machine code, use vector instructions and allocate nothing while being timed. A new .NET version can change that code, so the runtime version is saved with each session.

## Tests

`BenchmarkTests` uses made-up hardware and runs anywhere. The two tests that put real load on the processor, memory and drive are skipped unless `AMETHYST_BENCH_TESTS=1` is set; on the build server (`CI=true`) they run.

Before a release that advertises Benchmark Lab, on at least one NVIDIA and one AMD or Intel PC: run those tests, run Full System three times and check the spread against the thresholds, compare storage and memory with a known tool, stop a run halfway, record a game, and check that no test file is left.

## Changing a workload

Raise the test's version in `BenchCatalog`. Older results then stay in the history but are no longer compared with new ones.
